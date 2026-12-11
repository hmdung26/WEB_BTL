using Microsoft.EntityFrameworkCore;
using SalesManagement.Data;
using SalesManagement.Models;
using SalesManagement.Models.Enums;
using SalesManagement.Services.Interfaces;
using SalesManagement.ViewModels;

namespace SalesManagement.Services.Implementations;

public class WarrantyService : IWarrantyService
{
    private readonly AppDbContext _context;
    private readonly INotificationService _notificationService;

    public WarrantyService(AppDbContext context, INotificationService notificationService)
    {
        _context = context;
        _notificationService = notificationService;
    }

    public async Task<WarrantyLookupViewModel> LookupBySerialAsync(string serialNumber)
    {
        var serial = serialNumber.Trim();
        var model = new WarrantyLookupViewModel
        {
            SerialNumber = serial
        };

        var warehouseItem = await _context.WarehouseItems
            .Include(wi => wi.Product)
            .Include(wi => wi.ReservedOrder)
            .FirstOrDefaultAsync(wi => wi.SerialNumber == serial);

        model.WarehouseItem = warehouseItem;

        var warranty = await _context.Warranties
            .Include(w => w.WarehouseItem).ThenInclude(wi => wi!.Product)
            .Include(w => w.OrderItem).ThenInclude(oi => oi!.Product)
            .FirstOrDefaultAsync(w => w.SerialNumber == serial);

        model.Warranty = warranty;

        if (warranty is not null)
        {
            model.History = await _context.WarrantyHistories
                .Where(h => h.WarrantyId == warranty.Id)
                .OrderByDescending(h => h.CreatedAt)
                .ToListAsync();

            model.IsEligibleForWarranty = true;
            model.DeliveryDate = warranty.StartDate;
            model.ExpiryDate = warranty.EndDate;
            model.IsExpired = DateTime.Now > warranty.EndDate;
            return model;
        }

        if (warehouseItem is null)
        {
            model.LookupMessage = $"Không tìm thấy số serial \"{serial}\" trong hệ thống.";
            return model;
        }

        var order = warehouseItem.ReservedOrder;
        if (order is null || order.Status != OrderStatus.Delivered)
        {
            model.IsEligibleForWarranty = false;
            model.LookupMessage = "Serial này chưa thuộc đơn hàng nào ở trạng thái Đã giao (Delivered), chưa kích hoạt bảo hành.";
            return model;
        }

        var deliveryDate = order.DeliveredAt ?? order.CreatedAt;
        var expiryDate = deliveryDate.AddMonths(warehouseItem.Product.WarrantyPeriod);

        model.IsEligibleForWarranty = true;
        model.DeliveryDate = deliveryDate;
        model.ExpiryDate = expiryDate;
        model.IsExpired = DateTime.Now > expiryDate;

        return model;
    }

    public async Task<WarrantyRequestViewModel> PrepareRequestAsync(string? serialNumber)
    {
        var model = new WarrantyRequestViewModel
        {
            SerialNumber = serialNumber?.Trim()
        };

        if (string.IsNullOrWhiteSpace(model.SerialNumber))
        {
            return model;
        }

        var lookup = await LookupBySerialAsync(model.SerialNumber);
        if (lookup.IsEligibleForWarranty && lookup.WarehouseItem is not null)
        {
            model.ProductName = lookup.WarehouseItem.Product.Name;
            model.DeliveryDate = lookup.DeliveryDate;
            model.ExpiryDate = lookup.ExpiryDate;
            model.IsExpired = lookup.IsExpired;
        }

        return model;
    }

    public async Task<(bool Success, bool RequiresOutOfWarrantyConfirm, string? ErrorMessage, Warranty? Warranty)> SubmitRequestAsync(
        int userId, WarrantyRequestViewModel model)
    {
        var serial = model.SerialNumber!.Trim();

        var warehouseItem = await _context.WarehouseItems
            .Include(wi => wi.Product)
            .Include(wi => wi.ReservedOrder)
            .FirstOrDefaultAsync(wi => wi.SerialNumber == serial);

        if (warehouseItem is null || warehouseItem.ReservedOrder is null || warehouseItem.ReservedOrder.Status != OrderStatus.Delivered)
        {
            return (false, false, "Không tìm thấy sản phẩm thuộc đơn hàng đã giao (Delivered) với số serial này.", null);
        }

        var existing = await _context.Warranties.AnyAsync(w => w.SerialNumber == serial);
        if (existing)
        {
            return (false, false, "Sản phẩm này đã có hồ sơ bảo hành.", null);
        }

        var order = warehouseItem.ReservedOrder;
        var startDate = order.DeliveredAt ?? order.CreatedAt;
        var endDate = startDate.AddMonths(warehouseItem.Product.WarrantyPeriod);
        var isExpired = DateTime.Now > endDate;

        model.ProductName = warehouseItem.Product.Name;
        model.DeliveryDate = startDate;
        model.ExpiryDate = endDate;
        model.IsExpired = isExpired;

        if (isExpired && !model.AcceptOutOfWarrantyService)
        {
            return (false, true,
                "Sản phẩm đã hết hạn bảo hành. Vui lòng tích chọn xác nhận \"Tôi vẫn muốn gửi yêu cầu sửa chữa dịch vụ\" để tiếp tục.",
                null);
        }

        using var transaction = await _context.Database.BeginTransactionAsync();
        try
        {
            var orderItemId = await _context.OrderItems
                .Where(oi => oi.OrderId == order.Id && oi.ProductId == warehouseItem.ProductId)
                .Select(oi => (int?)oi.Id)
                .FirstOrDefaultAsync();

            var finalNote = isExpired
                ? $"[Sửa chữa dịch vụ - Hết hạn BH] {model.Note}".Trim()
                : model.Note;

            var warranty = new Warranty
            {
                SerialNumber = serial,
                WarehouseItemId = warehouseItem.Id,
                OrderItemId = orderItemId,
                UserId = userId,
                StartDate = startDate,
                EndDate = endDate,
                Status = WarrantyStatus.Pending,
                Note = finalNote
            };

            warranty.History.Add(new WarrantyHistory
            {
                Status = WarrantyStatus.Pending,
                Note = (isExpired ? "Khách hàng gửi yêu cầu sửa chữa dịch vụ (đã hết hạn bảo hành)." : "Khách hàng gửi yêu cầu bảo hành.")
                       + (string.IsNullOrWhiteSpace(model.Note) ? string.Empty : $" Mô tả: {model.Note}"),
                CreatedAt = DateTime.Now
            });

            warehouseItem.Status = WarehouseItemStatus.UnderWarranty;
            warehouseItem.LastUpdated = DateTime.Now;

            _context.Warranties.Add(warranty);
            await _context.SaveChangesAsync();

            await _notificationService.CreateAsync(
                userId,
                "Tiếp nhận yêu cầu bảo hành",
                $"Yêu cầu bảo hành cho serial {serial} đã được tiếp nhận (Trạng thái: Pending).");

            await transaction.CommitAsync();
            return (true, false, null, warranty);
        }
        catch
        {
            await transaction.RollbackAsync();
            throw;
        }
    }

    public async Task<(bool Success, string? ErrorMessage)> UpdateStatusAsync(
        int warrantyId, WarrantyStatus newStatus, string? note)
    {
        using var transaction = await _context.Database.BeginTransactionAsync();
        try
        {
            var warranty = await _context.Warranties
                .Include(w => w.WarehouseItem)
                .FirstOrDefaultAsync(w => w.Id == warrantyId);

            if (warranty is null)
            {
                return (false, "Không tìm thấy hồ sơ bảo hành.");
            }

            warranty.Status = newStatus;
            warranty.Note = note;

            _context.WarrantyHistories.Add(new WarrantyHistory
            {
                WarrantyId = warranty.Id,
                Status = newStatus,
                Note = string.IsNullOrWhiteSpace(note) ? $"Cập nhật trạng thái sang {newStatus}." : note.Trim(),
                CreatedAt = DateTime.Now
            });

            if (warranty.WarehouseItem is not null)
            {
                if (newStatus is WarrantyStatus.Completed or WarrantyStatus.Rejected)
                {
                    warranty.WarehouseItem.Status = WarehouseItemStatus.Sold;
                    warranty.WarehouseItem.LastUpdated = DateTime.Now;
                }
                else if (newStatus is WarrantyStatus.Pending or WarrantyStatus.Processing)
                {
                    warranty.WarehouseItem.Status = WarehouseItemStatus.UnderWarranty;
                    warranty.WarehouseItem.LastUpdated = DateTime.Now;
                }
            }

            await _context.SaveChangesAsync();

            var noteSuffix = string.IsNullOrWhiteSpace(note) ? string.Empty : $" Ghi chú: {note.Trim()}";
            await _notificationService.CreateAsync(
                warranty.UserId,
                "Cập nhật trạng thái bảo hành",
                $"Hồ sơ bảo hành serial {warranty.SerialNumber} đã chuyển sang trạng thái: {newStatus}.{noteSuffix}");

            await transaction.CommitAsync();
            return (true, null);
        }
        catch
        {
            await transaction.RollbackAsync();
            throw;
        }
    }
}
