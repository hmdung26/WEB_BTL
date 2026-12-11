using System.ComponentModel.DataAnnotations;
using SalesManagement.Models;

namespace SalesManagement.ViewModels;

public class WarrantyLookupViewModel
{
    [Required(ErrorMessage = "Vui lòng nhập số serial.")]
    [Display(Name = "Số serial")]
    public string? SerialNumber { get; set; }

    public Warranty? Warranty { get; set; }
    public WarehouseItem? WarehouseItem { get; set; }
    public List<WarrantyHistory> History { get; set; } = new();

    public bool IsEligibleForWarranty { get; set; }
    public DateTime? DeliveryDate { get; set; }
    public DateTime? ExpiryDate { get; set; }
    public bool IsExpired { get; set; }
    public string? LookupMessage { get; set; }
}
