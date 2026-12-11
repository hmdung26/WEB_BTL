using Microsoft.EntityFrameworkCore;
using SalesManagement.Data;
using SalesManagement.Models;
using SalesManagement.Models.Enums;
using SalesManagement.Services.Interfaces;

namespace SalesManagement.Services.Implementations;

public class OrderService : IOrderService
{
    private static readonly Dictionary<OrderStatus, OrderStatus[]> AllowedTransitions = new()
    {
        [OrderStatus.Pending] = new[] { OrderStatus.Processing, OrderStatus.Cancelled },
        [OrderStatus.Processing] = new[] { OrderStatus.Shipped, OrderStatus.Cancelled },
        [OrderStatus.Shipped] = new[] { OrderStatus.Delivered, OrderStatus.Returned },
        [OrderStatus.Delivered] = Array.Empty<OrderStatus>(),
        [OrderStatus.Cancelled] = Array.Empty<OrderStatus>(),
        [OrderStatus.Returned] = Array.Empty<OrderStatus>()
    };

    private readonly AppDbContext _context;
    private readonly ICartService _cartService;

    public OrderService(AppDbContext context, ICartService cartService)
    {
        _context = context;
        _cartService = cartService;
    }

    public static IReadOnlyList<OrderStatus> GetAllowedTransitions(OrderStatus current)
        => AllowedTransitions.TryGetValue(current, out var next) ? next : Array.Empty<OrderStatus>();

    public IReadOnlyList<OrderStatus> GetAllowedNextStatuses(OrderStatus currentStatus)
        => GetAllowedTransitions(currentStatus);

    public async Task<SalesOrder> CreateOrderFromCartAsync(
        ApplicationUser user, string customerName, string? customerPhone, string? customerAddress)
    {
        var cart = await _cartService.GetCartAsync();
        if (cart.Items.Count == 0)
        {
            throw new InvalidOperationException("Giỏ hàng trống.");
        }

        using var transaction = await _context.Database.BeginTransactionAsync();
        try
        {
            var productIds = cart.Items.Select(i => i.ProductId).Distinct().ToList();
            var products = await _context.Products
                .Where(p => productIds.Contains(p.Id))
                .ToDictionaryAsync(p => p.Id);

            var reservedByProduct = new List<WarehouseItem>();

            foreach (var item in cart.Items)
            {
                if (!products.TryGetValue(item.ProductId, out var product))
                {
                    throw new InvalidOperationException($"Sản phẩm mã #{item.ProductId} không tồn tại.");
                }

                var availableItems = await _context.WarehouseItems
                    .Where(w => w.ProductId == item.ProductId && w.Status == WarehouseItemStatus.Available)
                    .OrderBy(w => w.Id)
                    .Take(item.Quantity)
                    .ToListAsync();

                if (product.StockQuantity < item.Quantity || availableItems.Count < item.Quantity)
                {
                    var realAvailable = Math.Min(product.StockQuantity, availableItems.Count);
                    throw new InvalidOperationException(
                        $"Sản phẩm \"{product.Name}\" không đủ tồn kho thực tế (sẵn sàng: {realAvailable}).");
                }

                reservedByProduct.AddRange(availableItems);
            }

            // Validate promotion inside the transaction.
            var promotion = await ResolvePromotionAsync(cart.PromoCode, cart.SubTotal);
            var discount = promotion is null ? 0m : CalculateDiscount(promotion, cart.SubTotal);
            var totalAmount = Math.Max(0m, cart.SubTotal - discount);

            var order = new SalesOrder
            {
                CustomerName = customerName,
                CustomerPhone = customerPhone,
                CustomerAddress = customerAddress,
                SubTotal = cart.SubTotal,
                DiscountAmount = discount,
                TotalAmount = totalAmount,
                Status = OrderStatus.Pending,
                UserId = user.Id,
                PromotionId = promotion?.Id,
                Payment = new Payment
                {
                    Method = PaymentMethod.Cod,
                    Status = PaymentStatus.Pending,
                    Amount = totalAmount
                },
                OrderItems = cart.Items.Select(i => new OrderItem
                {
                    ProductId = i.ProductId,
                    Quantity = i.Quantity,
                    Price = i.Price,
                    SubTotal = i.SubTotal
                }).ToList()
            };

            foreach (var item in cart.Items)
            {
                products[item.ProductId].StockQuantity -= item.Quantity;
            }

            if (promotion is not null)
            {
                promotion.UsedCount++;
            }

            _context.Orders.Add(order);
            await _context.SaveChangesAsync();

            var now = DateTime.Now;
            foreach (var wi in reservedByProduct)
            {
                wi.OrderId = order.Id;
                wi.Status = WarehouseItemStatus.Reserved;
                wi.LastUpdated = now;
            }

            _context.Invoices.Add(new Invoice
            {
                OrderId = order.Id,
                InvoiceNumber = $"INV-{now:yyyyMMdd}-{order.Id}",
                IssuedAt = now
            });

            _context.Notifications.Add(new Notification
            {
                UserId = user.Id,
                Title = "Đặt hàng thành công",
                Message = $"Đặt hàng thành công. Mã đơn: #{order.Id}",
                Read = false
            });

            await _context.SaveChangesAsync();
            await transaction.CommitAsync();

            return order;
        }
        catch
        {
            await transaction.RollbackAsync();
            throw;
        }
    }

    public async Task CancelOrderAsync(int orderId, int userId)
    {
        using var transaction = await _context.Database.BeginTransactionAsync();
        try
        {
            var order = await _context.Orders
                .Include(o => o.OrderItems)
                .Include(o => o.Payment)
                .FirstOrDefaultAsync(o => o.Id == orderId && o.UserId == userId);

            if (order is null)
            {
                throw new InvalidOperationException("Không tìm thấy đơn hàng.");
            }

            if (order.Status != OrderStatus.Pending)
            {
                throw new InvalidOperationException(
                    "Chỉ có thể hủy đơn hàng khi đơn đang ở trạng thái Chờ xử lý (Pending).");
            }

            await ReleaseOrderInventoryAsync(order);
            order.Status = OrderStatus.Cancelled;

            _context.Notifications.Add(new Notification
            {
                UserId = userId,
                Title = $"Đơn hàng #{order.Id} đã hủy",
                Message = $"Đơn hàng #{order.Id} đã được hủy thành công.",
                Read = false
            });

            await _context.SaveChangesAsync();
            await transaction.CommitAsync();
        }
        catch
        {
            await transaction.RollbackAsync();
            throw;
        }
    }

    public async Task UpdateOrderStatusAsync(int orderId, OrderStatus newStatus)
    {
        using var transaction = await _context.Database.BeginTransactionAsync();
        try
        {
            var order = await _context.Orders
                .Include(o => o.OrderItems)
                .Include(o => o.Payment)
                .FirstOrDefaultAsync(o => o.Id == orderId);

            if (order is null)
            {
                throw new InvalidOperationException("Không tìm thấy đơn hàng.");
            }

            var allowed = GetAllowedTransitions(order.Status);
            if (!allowed.Contains(newStatus))
            {
                throw new InvalidOperationException(
                    $"Không thể chuyển trạng thái đơn hàng từ {order.Status} sang {newStatus}.");
            }

            var now = DateTime.Now;
            string notificationMessage;

            switch (order.Status, newStatus)
            {
                case (OrderStatus.Pending, OrderStatus.Processing):
                    notificationMessage = $"Đơn hàng #{order.Id} đã được xác nhận và đang xử lý.";
                    break;

                case (OrderStatus.Pending, OrderStatus.Cancelled):
                case (OrderStatus.Processing, OrderStatus.Cancelled):
                    await ReleaseOrderInventoryAsync(order);
                    notificationMessage = $"Đơn hàng #{order.Id} đã bị hủy.";
                    break;

                case (OrderStatus.Processing, OrderStatus.Shipped):
                    await MarkOrderWarehouseItemsSoldAsync(order.Id, now);
                    notificationMessage = $"Đơn hàng #{order.Id} đã xuất kho và đang được giao.";
                    break;

                case (OrderStatus.Shipped, OrderStatus.Delivered):
                    order.DeliveredAt = now;
                    await MarkOrderWarehouseItemsSoldAsync(order.Id, now);
                    if (order.Payment is not null
                        && order.Payment.Method == PaymentMethod.Cod
                        && order.Payment.Status == PaymentStatus.Pending)
                    {
                        order.Payment.Status = PaymentStatus.Paid;
                        order.Payment.PaidAt = now;
                    }
                    notificationMessage = $"Đơn hàng #{order.Id} đã giao thành công. Thời hạn bảo hành sản phẩm đã được kích hoạt.";
                    break;

                case (OrderStatus.Shipped, OrderStatus.Returned):
                    await ReleaseOrderInventoryAsync(order);
                    notificationMessage = $"Đơn hàng #{order.Id} đã được hoàn trả về kho.";
                    break;

                default:
                    throw new InvalidOperationException(
                        $"Không thể chuyển trạng thái đơn hàng từ {order.Status} sang {newStatus}.");
            }

            order.Status = newStatus;

            if (order.UserId.HasValue)
            {
                _context.Notifications.Add(new Notification
                {
                    UserId = order.UserId.Value,
                    Title = $"Đơn hàng #{order.Id} cập nhật trạng thái",
                    Message = notificationMessage,
                    Read = false
                });
            }

            await _context.SaveChangesAsync();
            await transaction.CommitAsync();
        }
        catch
        {
            await transaction.RollbackAsync();
            throw;
        }
    }

    private async Task MarkOrderWarehouseItemsSoldAsync(int orderId, DateTime timestamp)
    {
        var items = await _context.WarehouseItems
            .Where(w => w.OrderId == orderId && w.Status != WarehouseItemStatus.Sold)
            .ToListAsync();

        foreach (var wi in items)
        {
            wi.Status = WarehouseItemStatus.Sold;
            wi.LastUpdated = timestamp;
        }
    }

    private async Task ReleaseOrderInventoryAsync(SalesOrder order)
    {
        foreach (var item in order.OrderItems)
        {
            var product = await _context.Products.FirstOrDefaultAsync(p => p.Id == item.ProductId);
            if (product is not null)
            {
                product.StockQuantity += item.Quantity;
            }
        }

        var now = DateTime.Now;
        var linkedItems = await _context.WarehouseItems
            .Where(w => w.OrderId == order.Id)
            .ToListAsync();

        foreach (var wi in linkedItems)
        {
            wi.Status = WarehouseItemStatus.Available;
            wi.OrderId = null;
            wi.LastUpdated = now;
        }

        if (order.Payment is not null && order.Payment.Status == PaymentStatus.Paid)
        {
            order.Payment.Status = PaymentStatus.Refunded;
            order.Payment.PaidAt = null;
        }

        if (order.PromotionId.HasValue)
        {
            var promo = await _context.Promotions.FirstOrDefaultAsync(p => p.Id == order.PromotionId.Value);
            if (promo is not null && promo.UsedCount > 0)
            {
                promo.UsedCount--;
            }
        }
    }

    private async Task<Promotion?> ResolvePromotionAsync(string? code, decimal subTotal)
    {
        if (string.IsNullOrWhiteSpace(code))
        {
            return null;
        }

        var now = DateTime.Now;
        var promo = await _context.Promotions
            .FirstOrDefaultAsync(p => p.Code == code && p.Active);

        if (promo is null)
        {
            return null;
        }

        if (now < promo.StartAt || now > promo.EndAt)
        {
            return null;
        }

        if (promo.UsageLimit > 0 && promo.UsedCount >= promo.UsageLimit)
        {
            return null;
        }

        if (subTotal < promo.MinOrderValue)
        {
            return null;
        }

        return promo;
    }

    private static decimal CalculateDiscount(Promotion promo, decimal subTotal)
    {
        return promo.DiscountType == PromotionDiscountType.Percent
            ? Math.Round(subTotal * promo.DiscountValue / 100m, 2)
            : Math.Min(promo.DiscountValue, subTotal);
    }
}
