using Microsoft.EntityFrameworkCore;
using SalesManagement.Data;
using SalesManagement.Models.Enums;
using SalesManagement.Services.Interfaces;
using SalesManagement.ViewModels;

namespace SalesManagement.Services.Implementations;

public class ReportService : IReportService
{
    private readonly AppDbContext _context;

    public ReportService(AppDbContext context)
    {
        _context = context;
    }

    public async Task<DashboardViewModel> GetDashboardAsync()
    {
        var revenue = await _context.Orders
            .Where(o => o.Status == OrderStatus.Delivered)
            .SumAsync(o => (decimal?)o.TotalAmount) ?? 0m;

        var totalOrders = await _context.Orders.CountAsync();
        var pendingOrders = await _context.Orders
            .CountAsync(o => o.Status == OrderStatus.Pending || o.Status == OrderStatus.Processing);
        var totalProducts = await _context.Products.CountAsync();
        var totalUsers = await _context.Users.CountAsync();
        var totalWarehouse = await _context.WarehouseItems.CountAsync();
        var availableWarehouse = await _context.WarehouseItems
            .CountAsync(w => w.Status == WarehouseItemStatus.Available);

        var recentOrders = await _context.Orders
            .Include(o => o.User)
            .OrderByDescending(o => o.Id)
            .Take(8)
            .ToListAsync();

        return new DashboardViewModel
        {
            TotalRevenue = revenue,
            TotalOrders = totalOrders,
            PendingOrders = pendingOrders,
            TotalProducts = totalProducts,
            TotalUsers = totalUsers,
            TotalWarehouseItems = totalWarehouse,
            AvailableWarehouseItems = availableWarehouse,
            MonthlyRevenue = await GetMonthlyRevenueAsync(12),
            RecentOrders = recentOrders
        };
    }

    public async Task<List<MonthlyRevenueItem>> GetMonthlyRevenueAsync(int months = 12)
    {
        var start = new DateTime(DateTime.UtcNow.Year, DateTime.UtcNow.Month, 1).AddMonths(-(months - 1));

        var rows = await _context.Orders
            .Where(o => o.Status == OrderStatus.Delivered && o.CreatedAt >= start)
            .GroupBy(o => new { o.CreatedAt.Year, o.CreatedAt.Month })
            .Select(g => new
            {
                g.Key.Year,
                g.Key.Month,
                Revenue = g.Sum(o => o.TotalAmount),
                OrderCount = g.Count()
            })
            .ToListAsync();

        var map = rows.ToDictionary(r => (r.Year, r.Month));

        var result = new List<MonthlyRevenueItem>();
        var cursor = start;

        for (var i = 0; i < months; i++)
        {
            var key = (cursor.Year, cursor.Month);
            result.Add(new MonthlyRevenueItem
            {
                Year = key.Year,
                Month = key.Month,
                Revenue = map.TryGetValue(key, out var r) ? r.Revenue : 0m,
                OrderCount = map.TryGetValue(key, out r) ? r.OrderCount : 0
            });
            cursor = cursor.AddMonths(1);
        }

        return result;
    }

    public async Task<string> BuildReportPromptAsync()
    {
        var d = await GetDashboardAsync();

        var deliveredCount = await _context.Orders.CountAsync(o => o.Status == OrderStatus.Delivered);
        var inProgressStatuses = new[] { OrderStatus.Pending, OrderStatus.Processing, OrderStatus.Shipped };
        var projectedRevenue = await _context.Orders
            .Where(o => inProgressStatuses.Contains(o.Status))
            .SumAsync(o => (decimal?)o.TotalAmount) ?? 0m;
        var inProgressCount = await _context.Orders.CountAsync(o => inProgressStatuses.Contains(o.Status));
        var cancelledCount = await _context.Orders.CountAsync(o => o.Status == OrderStatus.Cancelled);
        var returnedCount = await _context.Orders.CountAsync(o => o.Status == OrderStatus.Returned);
        var cancelRate = d.TotalOrders > 0 ? (double)cancelledCount / d.TotalOrders * 100.0 : 0.0;

        var monthly = string.Join("; ",
            d.MonthlyRevenue.Select(m => $"tháng {m.Month:00}/{m.Year}: {m.Revenue:N0} đ ({m.OrderCount} đơn đã giao)"));

        return $@"Đây là số liệu kinh doanh hiện tại của cửa hàng PC & Linh kiện T17PC:
- Doanh thu thực nhận (Đơn đã giao - Delivered): {d.TotalRevenue:N0} đ ({deliveredCount} đơn)
- Doanh thu dự kiến (Đơn đang xử lý & đang giao - Pending + Processing + Shipped): {projectedRevenue:N0} đ ({inProgressCount} đơn)
- Tỷ lệ hủy đơn: {cancelRate:0.0}% ({cancelledCount}/{d.TotalOrders} đơn đã hủy; {returnedCount} đơn hoàn trả)
- Tổng đơn hàng: {d.TotalOrders} (trong đó {d.PendingOrders} đơn đang chờ xử lý / đang xử lý)
- Tổng sản phẩm: {d.TotalProducts}
- Tổng người dùng: {d.TotalUsers}
- Tồn kho: {d.AvailableWarehouseItems}/{d.TotalWarehouseItems} đơn vị sẵn sàng
- Doanh thu thực nhận 12 tháng gần nhất: {monthly}

Hãy viết một báo cáo ngắn gọn bằng tiếng Việt phân tích tách biệt doanh thu thực nhận, doanh thu dự kiến và tỷ lệ hủy đơn, đồng thời đưa ra các gợi ý cải thiện vận hành.";
    }
}
