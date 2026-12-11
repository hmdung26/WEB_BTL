using SalesManagement.Models;
using SalesManagement.Models.Enums;

namespace SalesManagement.Services.Interfaces;

public interface IOrderService
{
    /// <summary>
    /// Creates an order from the current user's cart inside a database transaction,
    /// validates real stock & serial availability, applies valid promotion,
    /// deducts stock, reserves warehouse items, and creates payment, invoice, and notification.
    /// </summary>
    Task<SalesOrder> CreateOrderFromCartAsync(ApplicationUser user, string customerName, string? customerPhone, string? customerAddress);

    /// <summary>
    /// Allows a customer to cancel their own order only while it is still Pending.
    /// </summary>
    Task CancelOrderAsync(int orderId, int userId);

    /// <summary>
    /// Transitions an order through the validated state machine inside a transaction,
    /// synchronizing Product.StockQuantity, WarehouseItems, Payment, DeliveredAt, and Notification.
    /// </summary>
    Task UpdateOrderStatusAsync(int orderId, OrderStatus newStatus);

    /// <summary>
    /// Returns the valid next statuses allowed from the current status.
    /// </summary>
    IReadOnlyList<OrderStatus> GetAllowedNextStatuses(OrderStatus currentStatus);
}
