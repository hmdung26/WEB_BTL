using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace SalesManagement.Controllers.Admin;

[Authorize(Roles = "Admin,Staff")]
public class AdminController : Controller
{
    public IActionResult Index()
    {
        return View();
    }
}
