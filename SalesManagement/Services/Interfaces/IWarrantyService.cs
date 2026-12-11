using SalesManagement.Models;
using SalesManagement.Models.Enums;
using SalesManagement.ViewModels;

namespace SalesManagement.Services.Interfaces;

public interface IWarrantyService
{
    Task<WarrantyLookupViewModel> LookupBySerialAsync(string serialNumber);
    Task<WarrantyRequestViewModel> PrepareRequestAsync(string? serialNumber);
    Task<(bool Success, bool RequiresOutOfWarrantyConfirm, string? ErrorMessage, Warranty? Warranty)> SubmitRequestAsync(int userId, WarrantyRequestViewModel model);
    Task<(bool Success, string? ErrorMessage)> UpdateStatusAsync(int warrantyId, WarrantyStatus newStatus, string? note);
}
