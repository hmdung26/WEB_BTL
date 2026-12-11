using System.ComponentModel.DataAnnotations;

namespace SalesManagement.ViewModels;

public class WarrantyRequestViewModel
{
    [Required(ErrorMessage = "Vui lòng nhập số serial.")]
    [Display(Name = "Số serial")]
    public string? SerialNumber { get; set; }

    [Display(Name = "Mô tả sự cố")]
    public string? Note { get; set; }

    [Display(Name = "Tôi vẫn muốn gửi yêu cầu sửa chữa dịch vụ")]
    public bool AcceptOutOfWarrantyService { get; set; }

    public bool IsExpired { get; set; }
    public string? ProductName { get; set; }
    public DateTime? DeliveryDate { get; set; }
    public DateTime? ExpiryDate { get; set; }
}
