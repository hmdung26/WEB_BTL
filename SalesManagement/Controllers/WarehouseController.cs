using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.EntityFrameworkCore;
using SalesManagement.Data;
using SalesManagement.Models;
using SalesManagement.Models.Enums;
using SalesManagement.ViewModels;

namespace SalesManagement.Controllers;

[Authorize(Roles = "Admin,Staff")]
public class WarehouseController : Controller
{
    private readonly AppDbContext _context;

    public WarehouseController(AppDbContext context)
    {
        _context = context;
    }

    [HttpGet]
    public async Task<IActionResult> Index(int? productId, string? status, string? keyword)
    {
        var query = _context.WarehouseItems
            .Include(w => w.Product)
            .Include(w => w.ReservedOrder)
            .AsQueryable();

        if (productId.HasValue)
        {
            query = query.Where(w => w.ProductId == productId.Value);
        }

        if (!string.IsNullOrWhiteSpace(status) && Enum.TryParse<WarehouseItemStatus>(status, true, out var parsed))
        {
            query = query.Where(w => w.Status == parsed);
        }

        if (!string.IsNullOrWhiteSpace(keyword))
        {
            var kw = keyword.Trim();
            query = query.Where(w =>
                w.SerialNumber.Contains(kw) || w.Barcode.Contains(kw) || (w.ShelfLocation != null && w.ShelfLocation.Contains(kw)));
        }

        var items = await query
            .OrderByDescending(w => w.Id)
            .Take(500)
            .ToListAsync();

        var model = new WarehouseListViewModel
        {
            Items = items,
            ProductId = productId,
            Status = status,
            Keyword = keyword,
            TotalCount = items.Count,
            ProductOptions = await _context.Products
                .OrderBy(p => p.Name)
                .Select(p => new SelectListItem(p.Name, p.Id.ToString()))
                .ToListAsync()
        };

        return View(model);
    }

    [HttpGet]
    public async Task<IActionResult> Create()
    {
        var model = new WarehouseFormViewModel();
        await PopulateOptionsAsync(model);
        return View(model);
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Create(WarehouseFormViewModel model)
    {
        await PopulateOptionsAsync(model);

        if (!ModelState.IsValid)
        {
            return View(model);
        }

        model.Barcode = model.Barcode.Trim();
        model.SerialNumber = model.SerialNumber.Trim();

        if (await _context.WarehouseItems.AnyAsync(w => w.Barcode == model.Barcode))
        {
            ModelState.AddModelError(nameof(model.Barcode), "Mã vạch đã tồn tại trong kho.");
        }

        if (await _context.WarehouseItems.AnyAsync(w => w.SerialNumber == model.SerialNumber))
        {
            ModelState.AddModelError(nameof(model.SerialNumber), "Số serial đã tồn tại trong kho.");
        }

        var product = await _context.Products.FirstOrDefaultAsync(p => p.Id == model.ProductId);
        if (product is null)
        {
            ModelState.AddModelError(nameof(model.ProductId), "Sản phẩm không tồn tại.");
        }

        if (!ModelState.IsValid)
        {
            return View(model);
        }

        using var transaction = await _context.Database.BeginTransactionAsync();
        try
        {
            _context.WarehouseItems.Add(new WarehouseItem
            {
                Barcode = model.Barcode,
                SerialNumber = model.SerialNumber,
                ShelfLocation = model.ShelfLocation?.Trim(),
                Status = model.Status,
                ProductId = model.ProductId,
                LastUpdated = DateTime.Now
            });

            if (model.Status == WarehouseItemStatus.Available)
            {
                product!.StockQuantity += 1;
            }

            await _context.SaveChangesAsync();
            await transaction.CommitAsync();

            TempData["StatusMessage"] = "Thêm đơn vị hàng vào kho thành công.";
            return RedirectToAction(nameof(Index));
        }
        catch (DbUpdateException)
        {
            await transaction.RollbackAsync();
            ModelState.AddModelError(nameof(model.SerialNumber), "Số serial hoặc mã vạch bị trùng lặp trong hệ thống.");
            return View(model);
        }
    }

    [HttpGet]
    public async Task<IActionResult> Edit(int id)
    {
        var item = await _context.WarehouseItems.FirstOrDefaultAsync(w => w.Id == id);
        if (item is null)
        {
            return NotFound();
        }

        var model = new WarehouseFormViewModel
        {
            Id = item.Id,
            Barcode = item.Barcode,
            SerialNumber = item.SerialNumber,
            ShelfLocation = item.ShelfLocation,
            Status = item.Status,
            ProductId = item.ProductId
        };

        await PopulateOptionsAsync(model);
        return View(model);
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Edit(int id, WarehouseFormViewModel model)
    {
        var item = await _context.WarehouseItems.FirstOrDefaultAsync(w => w.Id == id);
        if (item is null)
        {
            return NotFound();
        }

        await PopulateOptionsAsync(model);

        if (!ModelState.IsValid)
        {
            return View(model);
        }

        model.Barcode = model.Barcode.Trim();
        model.SerialNumber = model.SerialNumber.Trim();

        if (await _context.WarehouseItems.AnyAsync(w => w.Barcode == model.Barcode && w.Id != id))
        {
            ModelState.AddModelError(nameof(model.Barcode), "Mã vạch đã tồn tại trong kho.");
        }

        if (await _context.WarehouseItems.AnyAsync(w => w.SerialNumber == model.SerialNumber && w.Id != id))
        {
            ModelState.AddModelError(nameof(model.SerialNumber), "Số serial đã tồn tại trong kho.");
        }

        if (item.OrderId.HasValue && (model.ProductId != item.ProductId || model.Status != item.Status))
        {
            ModelState.AddModelError(string.Empty, "Không thể đổi sản phẩm hoặc trạng thái của serial đã gắn với đơn hàng.");
        }

        if (!ModelState.IsValid)
        {
            return View(model);
        }

        using var transaction = await _context.Database.BeginTransactionAsync();
        try
        {
            var oldProductId = item.ProductId;
            var oldStatus = item.Status;

            if (oldStatus == WarehouseItemStatus.Available &&
                (model.Status != WarehouseItemStatus.Available || model.ProductId != oldProductId))
            {
                var oldProduct = await _context.Products.FirstOrDefaultAsync(p => p.Id == oldProductId);
                if (oldProduct is not null)
                {
                    oldProduct.StockQuantity = Math.Max(0, oldProduct.StockQuantity - 1);
                }
            }

            if (model.Status == WarehouseItemStatus.Available &&
                (oldStatus != WarehouseItemStatus.Available || model.ProductId != oldProductId))
            {
                var newProduct = await _context.Products.FirstOrDefaultAsync(p => p.Id == model.ProductId);
                if (newProduct is not null)
                {
                    newProduct.StockQuantity += 1;
                }
            }

            item.Barcode = model.Barcode;
            item.SerialNumber = model.SerialNumber;
            item.ShelfLocation = model.ShelfLocation?.Trim();
            item.Status = model.Status;
            item.ProductId = model.ProductId;
            item.LastUpdated = DateTime.Now;

            await _context.SaveChangesAsync();
            await transaction.CommitAsync();

            TempData["StatusMessage"] = "Cập nhật đơn vị hàng thành công.";
            return RedirectToAction(nameof(Index));
        }
        catch (DbUpdateException)
        {
            await transaction.RollbackAsync();
            ModelState.AddModelError(nameof(model.SerialNumber), "Số serial hoặc mã vạch bị trùng lặp trong hệ thống.");
            return View(model);
        }
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> UpdateStatus(int id, WarehouseItemStatus status, string? shelfLocation)
    {
        var item = await _context.WarehouseItems.FirstOrDefaultAsync(w => w.Id == id);
        if (item is null)
        {
            return NotFound();
        }

        if (item.OrderId.HasValue)
        {
            TempData["Error"] = "Không thể thay đổi trạng thái trực tiếp của đơn vị hàng đang gắn với đơn hàng (hãy xử lý qua quản lý đơn hàng).";
            return RedirectToAction(nameof(Index));
        }

        using var transaction = await _context.Database.BeginTransactionAsync();
        try
        {
            var oldStatus = item.Status;
            if (oldStatus != status)
            {
                var product = await _context.Products.FirstOrDefaultAsync(p => p.Id == item.ProductId);
                if (product is not null)
                {
                    if (oldStatus != WarehouseItemStatus.Available && status == WarehouseItemStatus.Available)
                    {
                        product.StockQuantity += 1;
                    }
                    else if (oldStatus == WarehouseItemStatus.Available && status != WarehouseItemStatus.Available)
                    {
                        product.StockQuantity = Math.Max(0, product.StockQuantity - 1);
                    }
                }
            }

            item.Status = status;
            if (!string.IsNullOrWhiteSpace(shelfLocation))
            {
                item.ShelfLocation = shelfLocation.Trim();
            }

            item.LastUpdated = DateTime.Now;
            await _context.SaveChangesAsync();
            await transaction.CommitAsync();

            TempData["StatusMessage"] = $"Đã cập nhật trạng thái cho serial {item.SerialNumber}.";
        }
        catch
        {
            await transaction.RollbackAsync();
            TempData["Error"] = "Có lỗi khi cập nhật trạng thái kho.";
        }

        return RedirectToAction(nameof(Index));
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Delete(int id)
    {
        var item = await _context.WarehouseItems.FirstOrDefaultAsync(w => w.Id == id);
        if (item is null)
        {
            return NotFound();
        }

        if (item.OrderId.HasValue)
        {
            TempData["Error"] = "Không thể xóa đơn vị hàng đã gắn với đơn hàng.";
            return RedirectToAction(nameof(Index));
        }

        using var transaction = await _context.Database.BeginTransactionAsync();
        try
        {
            if (item.Status == WarehouseItemStatus.Available)
            {
                var product = await _context.Products.FirstOrDefaultAsync(p => p.Id == item.ProductId);
                if (product is not null)
                {
                    product.StockQuantity = Math.Max(0, product.StockQuantity - 1);
                }
            }

            _context.WarehouseItems.Remove(item);
            await _context.SaveChangesAsync();
            await transaction.CommitAsync();

            TempData["StatusMessage"] = "Đã xóa đơn vị hàng khỏi kho.";
        }
        catch
        {
            await transaction.RollbackAsync();
            TempData["Error"] = "Không thể xóa đơn vị hàng khỏi kho.";
        }

        return RedirectToAction(nameof(Index));
    }

    private async Task PopulateOptionsAsync(WarehouseFormViewModel model)
    {
        model.ProductOptions = await _context.Products
            .OrderBy(p => p.Name)
            .Select(p => new SelectListItem(p.Name, p.Id.ToString()))
            .ToListAsync();
    }
}
