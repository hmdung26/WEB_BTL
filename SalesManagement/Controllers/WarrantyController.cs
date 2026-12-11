using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using SalesManagement.Data;
using SalesManagement.Models;
using SalesManagement.Models.Enums;
using SalesManagement.Services.Interfaces;
using SalesManagement.ViewModels;

namespace SalesManagement.Controllers;

[Authorize]
public class WarrantyController : Controller
{
    private readonly AppDbContext _context;
    private readonly UserManager<ApplicationUser> _userManager;
    private readonly IWarrantyService _warrantyService;

    public WarrantyController(
        AppDbContext context,
        UserManager<ApplicationUser> userManager,
        IWarrantyService warrantyService)
    {
        _context = context;
        _userManager = userManager;
        _warrantyService = warrantyService;
    }

    // ---- Customer: look up warranty by serial ----

    [HttpGet]
    public async Task<IActionResult> Lookup(string? serialNumber = null)
    {
        if (string.IsNullOrWhiteSpace(serialNumber))
        {
            return View(new WarrantyLookupViewModel());
        }

        var model = await _warrantyService.LookupBySerialAsync(serialNumber);
        return View(model);
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Lookup(WarrantyLookupViewModel model)
    {
        if (string.IsNullOrWhiteSpace(model.SerialNumber))
        {
            return View(model);
        }

        var result = await _warrantyService.LookupBySerialAsync(model.SerialNumber);
        return View(result);
    }

    // ---- Customer: submit a warranty request ----

    [HttpGet]
    public async Task<IActionResult> Submit(string? serialNumber = null)
    {
        var model = await _warrantyService.PrepareRequestAsync(serialNumber);
        return View(model);
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Submit(WarrantyRequestViewModel model)
    {
        if (!ModelState.IsValid)
        {
            return View(model);
        }

        var user = await _userManager.GetUserAsync(User);
        if (user is null)
        {
            return Challenge();
        }

        var result = await _warrantyService.SubmitRequestAsync(user.Id, model);
        if (!result.Success)
        {
            if (result.RequiresOutOfWarrantyConfirm)
            {
                ModelState.AddModelError(nameof(model.AcceptOutOfWarrantyService), result.ErrorMessage!);
            }
            else
            {
                ModelState.AddModelError(nameof(model.SerialNumber), result.ErrorMessage!);
            }

            return View(model);
        }

        TempData["StatusMessage"] = "Yêu cầu bảo hành đã được gửi. Vui lòng chờ nhân viên xử lý.";
        return RedirectToAction(nameof(Lookup), new { serialNumber = result.Warranty!.SerialNumber });
    }

    // ---- Staff/Admin: manage warranty requests ----

    [HttpGet]
    [Authorize(Roles = "Admin,Staff")]
    public async Task<IActionResult> Index()
    {
        var warranties = await _context.Warranties
            .Include(w => w.User)
            .Include(w => w.WarehouseItem).ThenInclude(wi => wi!.Product)
            .OrderByDescending(w => w.Id)
            .ToListAsync();

        return View(warranties);
    }

    [HttpPost]
    [Authorize(Roles = "Admin,Staff")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> UpdateStatus(int id, WarrantyStatus status, string? note)
    {
        var result = await _warrantyService.UpdateStatusAsync(id, status, note);
        if (!result.Success)
        {
            TempData["Error"] = result.ErrorMessage;
            return RedirectToAction(nameof(Index));
        }

        TempData["StatusMessage"] = "Đã cập nhật trạng thái bảo hành và gửi thông báo cho khách hàng.";
        return RedirectToAction(nameof(Index));
    }
}
