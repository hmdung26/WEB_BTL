using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using SalesManagement.Models;
using SalesManagement.Models.Enums;

namespace SalesManagement.Data;

public static class DbInitializer
{
    public static async Task InitializeAsync(IServiceProvider services)
    {
        var context = services.GetRequiredService<AppDbContext>();
        var roleManager = services.GetRequiredService<RoleManager<IdentityRole<int>>>();
        var userManager = services.GetRequiredService<UserManager<ApplicationUser>>();

        await context.Database.MigrateAsync();
        await UpgradeLegacyDataIfNeededAsync(context);

        await SeedRolesAsync(roleManager);
        await SeedUsersAsync(userManager);
        await SeedCatalogAsync(context);
        await SeedWarehouseAsync(context);
        await SeedPromotionsAsync(context);
    }

    private static async Task UpgradeLegacyDataIfNeededAsync(AppDbContext context)
    {
        // Normalize legacy enum string values before any EF Core entity queries read them.
        await context.Database.ExecuteSqlRawAsync(@"
            UPDATE WarehouseItems SET Status = 'Defective' WHERE Status = 'Damaged';
            UPDATE WarehouseItems SET Status = 'UnderWarranty' WHERE Status = 'Warranty';
            UPDATE Warranties SET Status = 'Pending' WHERE Status IN ('Active', 'Requested');
            UPDATE Warranties SET Status = 'Processing' WHERE Status IN ('Inspecting', 'Repairing', 'Replaced');
            UPDATE Warranties SET Status = 'Rejected' WHERE Status = 'Expired';
            UPDATE WarrantyHistories SET Status = 'Pending' WHERE Status IN ('Active', 'Requested');
            UPDATE WarrantyHistories SET Status = 'Processing' WHERE Status IN ('Inspecting', 'Repairing', 'Replaced');
            UPDATE WarrantyHistories SET Status = 'Rejected' WHERE Status = 'Expired';
        ");

        var hasLegacyCatalog =
            await context.Categories.AnyAsync(c => c.Name == "Phones" || c.Name == "Electronics")
            || await context.Products.AnyAsync(p => p.Name == "iPhone 15 Pro Max" || p.Name == "Galaxy S24 Ultra");

        var hasNewPcCatalog = await context.Categories.AnyAsync(c => c.Name == "PC Gaming - Đồ họa");

        if (!hasLegacyCatalog || hasNewPcCatalog)
        {
            return;
        }

        using var tx = await context.Database.BeginTransactionAsync();
        await context.Database.ExecuteSqlRawAsync(@"
            DELETE FROM WarrantyHistories;
            DELETE FROM Warranties;
            DELETE FROM ProductReviews;
            DELETE FROM Invoices;
            DELETE FROM Payments;
            DELETE FROM OrderItems;
            DELETE FROM WarehouseItems;
            DELETE FROM orders;
            DELETE FROM ProductImages;
            DELETE FROM Products;
            DELETE FROM Categories;
            DELETE FROM Brands;
            DELETE FROM Banners;
            DELETE FROM Promotions;
            DELETE FROM Notifications;
        ");
        await tx.CommitAsync();
    }

    private static async Task SeedRolesAsync(RoleManager<IdentityRole<int>> roleManager)
    {
        foreach (var role in new[] { "User", "Staff", "Admin" })
        {
            if (!await roleManager.RoleExistsAsync(role))
            {
                await roleManager.CreateAsync(new IdentityRole<int>(role));
            }
        }
    }

    private static async Task SeedUsersAsync(UserManager<ApplicationUser> userManager)
    {
        await EnsureUserAsync(userManager, "admin", "admin@t17pc.vn", "Quản trị viên T17PC", "0901000001", "Hà Nội", "admin123", "Admin");
        await EnsureUserAsync(userManager, "staff", "staff@t17pc.vn", "Nhân viên kho & đơn hàng", "0901000002", "Hà Nội", "staff123", "Staff");
        await EnsureUserAsync(userManager, "user", "khachhang@t17pc.vn", "Nguyễn Minh Quân", "0901000003", "TP. Hồ Chí Minh", "user123", "User");
    }

    private static async Task EnsureUserAsync(
        UserManager<ApplicationUser> userManager,
        string userName,
        string email,
        string fullName,
        string phone,
        string address,
        string password,
        string role)
    {
        if (await userManager.FindByNameAsync(userName) is not null)
        {
            return;
        }

        var user = new ApplicationUser
        {
            UserName = userName,
            Email = email,
            FullName = fullName,
            Phone = phone,
            Address = address,
            EmailConfirmed = true
        };

        var result = await userManager.CreateAsync(user, password);
        if (result.Succeeded)
        {
            await userManager.AddToRoleAsync(user, role);
        }
    }

    private static async Task SeedCatalogAsync(AppDbContext context)
    {
        if (!await context.Banners.AnyAsync())
        {
            context.Banners.AddRange(
                new Banner
                {
                    Title = "PC Gaming & Workstation T17PC",
                    Subtitle = "Cấu hình RTX 40 Series - Hiệu năng đỉnh cao, bảo hành chính hãng",
                    ImageUrl = "/images/banners/banner-pc-gaming.png",
                    LinkUrl = "/Product",
                    SortOrder = 1,
                    Active = true
                },
                new Banner
                {
                    Title = "Linh kiện PC Chính hãng",
                    Subtitle = "CPU, VGA, Mainboard, RAM, SSD - Đủ mã Serial sẵn sàng giao ngay",
                    ImageUrl = "/images/banners/banner-components.png",
                    LinkUrl = "/Product",
                    SortOrder = 2,
                    Active = true
                });
        }

        if (await context.Categories.AnyAsync())
        {
            await context.SaveChangesAsync();
            return;
        }

        var catPc = new Category { Name = "PC Gaming - Đồ họa", Description = "Máy tính để bàn lắp ráp đồng bộ hiệu năng cao" };
        var catCpu = new Category { Name = "Vi xử lý (CPU)", Description = "Bộ vi xử lý Intel Core & AMD Ryzen" };
        var catVga = new Category { Name = "Card màn hình (VGA)", Description = "Card đồ họa NVIDIA GeForce & AMD Radeon" };
        var catMain = new Category { Name = "Bo mạch chủ (Mainboard)", Description = "Bo mạch chủ Intel & AMD" };
        var catRam = new Category { Name = "RAM", Description = "Bộ nhớ trong DDR4 / DDR5" };
        var catSsd = new Category { Name = "Ổ cứng SSD", Description = "Ổ cứng thể rắn NVMe PCIe tốc độ cao" };
        var catMonitor = new Category { Name = "Màn hình", Description = "Màn hình Gaming & Đồ họa" };

        context.Categories.AddRange(catPc, catCpu, catVga, catMain, catRam, catSsd, catMonitor);

        var brandAsus = new Brand { Name = "ASUS", Description = "ASUS Republic of Gamers & TUF Gaming" };
        var brandMsi = new Brand { Name = "MSI", Description = "Micro-Star International" };
        var brandGigabyte = new Brand { Name = "GIGABYTE", Description = "GIGABYTE Technology" };
        var brandIntel = new Brand { Name = "Intel", Description = "Intel Corporation" };
        var brandAmd = new Brand { Name = "AMD", Description = "Advanced Micro Devices" };
        var brandKingston = new Brand { Name = "Kingston", Description = "Kingston Technology" };
        var brandCorsair = new Brand { Name = "Corsair", Description = "Corsair Components" };

        context.Brands.AddRange(brandAsus, brandMsi, brandGigabyte, brandIntel, brandAmd, brandKingston, brandCorsair);

        var products = new List<Product>
        {
            new()
            {
                Name = "PC Gaming T17 RTX 4060 Ti",
                Description = "Bộ PC Gaming & Đồ họa tối ưu cho game 2K và dựng video chuyên nghiệp.",
                Specifications = "CPU: Intel Core i5-14600KF\nVGA: ASUS TUF RTX 4060 Ti 8GB\nRAM: 32GB DDR5 6000MHz\nSSD: 1TB NVMe PCIe 4.0\nNguồn: 750W 80 Plus Gold",
                Price = 28990000m,
                StockQuantity = 6,
                WarrantyPeriod = 36,
                ImageUrl = "/images/products/pc-gaming-rtx4060ti.png",
                Category = catPc,
                Brand = brandAsus,
                ProductImages = new List<ProductImage>
                {
                    new() { ImageUrl = "/images/products/pc-gaming-rtx4060ti.png", SortOrder = 0 }
                }
            },
            new()
            {
                Name = "CPU Intel Core i7-14700K",
                Description = "Vi xử lý Intel thế hệ 14 với 20 nhân 28 luồng, xung nhịp tối đa 5.6GHz.",
                Specifications = "Socket: LGA 1700\nSố nhân/luồng: 20 nhân (8P+12E) / 28 luồng\nXung nhịp Boost: 5.6GHz\nBộ nhớ đệm: 33MB Intel Smart Cache",
                Price = 10990000m,
                StockQuantity = 8,
                WarrantyPeriod = 36,
                ImageUrl = "/images/products/cpu-intel-i7-14700k.png",
                Category = catCpu,
                Brand = brandIntel,
                ProductImages = new List<ProductImage>
                {
                    new() { ImageUrl = "/images/products/cpu-intel-i7-14700k.png", SortOrder = 0 }
                }
            },
            new()
            {
                Name = "CPU AMD Ryzen 7 7800X3D",
                Description = "Vi xử lý chuyên game hàng đầu sử dụng công nghệ 3D V-Cache dung lượng lớn.",
                Specifications = "Socket: AM5\nSố nhân/luồng: 8 nhân / 16 luồng\nXung nhịp Boost: 5.0GHz\nL3 Cache: 96MB 3D V-Cache\nTDP: 120W",
                Price = 11490000m,
                StockQuantity = 8,
                WarrantyPeriod = 36,
                ImageUrl = "/images/products/cpu-amd-ryzen7-7800x3d.png",
                Category = catCpu,
                Brand = brandAmd,
                ProductImages = new List<ProductImage>
                {
                    new() { ImageUrl = "/images/products/cpu-amd-ryzen7-7800x3d.png", SortOrder = 0 }
                }
            },
            new()
            {
                Name = "VGA ASUS TUF Gaming RTX 4060 Ti 8GB",
                Description = "Card đồ họa tản nhiệt 3 quạt Axial-tech bền bỉ, hỗ trợ DLSS 3 và Ray Tracing.",
                Specifications = "GPU: NVIDIA GeForce RTX 4060 Ti\nVRAM: 8GB GDDR6 (128-bit)\nBoost Clock: 2685 MHz (OC)\nCổng xuất: 1x HDMI 2.1a, 3x DisplayPort 1.4a\nNguồn đề xuất: 650W",
                Price = 12490000m,
                StockQuantity = 8,
                WarrantyPeriod = 36,
                ImageUrl = "/images/products/vga-asus-tuf-rtx4060ti.png",
                Category = catVga,
                Brand = brandAsus,
                ProductImages = new List<ProductImage>
                {
                    new() { ImageUrl = "/images/products/vga-asus-tuf-rtx4060ti.png", SortOrder = 0 }
                }
            },
            new()
            {
                Name = "Mainboard MSI MAG B760M Mortar WiFi II",
                Description = "Bo mạch chủ mATX trang bị dàn VRM 12+1+1 phase, hỗ trợ DDR5 và Wi-Fi 6E.",
                Specifications = "Chipset: Intel B760 (LGA 1700)\nKích thước: Micro-ATX\nRAM: 4 khe DDR5 tối đa 192GB\nKhe M.2: 3x M.2 PCIe 4.0\nKết nối: LAN 2.5G, Wi-Fi 6E, Bluetooth 5.3",
                Price = 4690000m,
                StockQuantity = 8,
                WarrantyPeriod = 36,
                ImageUrl = "/images/products/mainboard-msi-b760m.png",
                Category = catMain,
                Brand = brandMsi,
                ProductImages = new List<ProductImage>
                {
                    new() { ImageUrl = "/images/products/mainboard-msi-b760m.png", SortOrder = 0 }
                }
            },
            new()
            {
                Name = "RAM Corsair Vengeance RGB 32GB DDR5 6000MHz",
                Description = "Kit RAM 2x16GB DDR5 tốc độ cao, tản nhiệt nhôm đen và LED RGB 10 vùng.",
                Specifications = "Dung lượng: 32GB (2 x 16GB)\nChuẩn: DDR5\nBus: 6000MHz\nĐộ trễ: CL36\nHỗ trợ: Intel XMP 3.0 & AMD EXPO",
                Price = 3290000m,
                StockQuantity = 10,
                WarrantyPeriod = 36,
                ImageUrl = "/images/products/ram-corsair-ddr5.png",
                Category = catRam,
                Brand = brandCorsair,
                ProductImages = new List<ProductImage>
                {
                    new() { ImageUrl = "/images/products/ram-corsair-ddr5.png", SortOrder = 0 }
                }
            },
            new()
            {
                Name = "SSD Kingston KC3000 1TB PCIe 4.0 NVMe",
                Description = "Ổ cứng SSD hiệu năng cao chuẩn PCIe 4.0 cho tốc độ đọc ghi lên tới 7000 MB/s.",
                Specifications = "Dung lượng: 1TB\nChuẩn giao tiếp: M.2 2280 NVMe PCIe Gen 4.0 x4\nTốc độ đọc: 7,000 MB/s\nTốc độ ghi: 6,000 MB/s\nĐộ bền: 800 TBW",
                Price = 2390000m,
                StockQuantity = 10,
                WarrantyPeriod = 60,
                ImageUrl = "/images/products/ssd-kingston-kc3000.png",
                Category = catSsd,
                Brand = brandKingston,
                ProductImages = new List<ProductImage>
                {
                    new() { ImageUrl = "/images/products/ssd-kingston-kc3000.png", SortOrder = 0 }
                }
            },
            new()
            {
                Name = "Màn hình GIGABYTE M27Q 27\" 2K IPS 170Hz",
                Description = "Màn hình Gaming 27 inch độ phân giải QHD tấm nền SS IPS 170Hz chuẩn màu đồ họa.",
                Specifications = "Kích thước: 27 inch phẳng\nĐộ phân giải: 2560 x 1440 (QHD 2K)\nTấm nền: SS IPS\nTần số quét: 170Hz (1ms MPRT)\nĐộ phủ màu: 95% DCI-P3, KVM Switch",
                Price = 6990000m,
                StockQuantity = 6,
                WarrantyPeriod = 36,
                ImageUrl = "/images/products/monitor-gigabyte-m27q.png",
                Category = catMonitor,
                Brand = brandGigabyte,
                ProductImages = new List<ProductImage>
                {
                    new() { ImageUrl = "/images/products/monitor-gigabyte-m27q.png", SortOrder = 0 }
                }
            }
        };

        context.Products.AddRange(products);
        await context.SaveChangesAsync();
    }

    private static async Task SeedWarehouseAsync(AppDbContext context)
    {
        if (await context.WarehouseItems.AnyAsync())
        {
            return;
        }

        var products = await context.Products.OrderBy(p => p.Id).ToListAsync();
        var shelfCounter = 0;

        foreach (var product in products)
        {
            var prefix = GetSerialPrefix(product.Name);
            for (var i = 1; i <= product.StockQuantity; i++)
            {
                shelfCounter++;
                context.WarehouseItems.Add(new WarehouseItem
                {
                    ProductId = product.Id,
                    Barcode = $"BC-{prefix}-{i:D4}",
                    SerialNumber = $"SN-{prefix}-{i:D4}",
                    Status = WarehouseItemStatus.Available,
                    ShelfLocation = $"K-{(shelfCounter % 8) + 1:D2}",
                    LastUpdated = DateTime.Now
                });
            }
        }

        await context.SaveChangesAsync();
    }

    private static async Task SeedPromotionsAsync(AppDbContext context)
    {
        if (await context.Promotions.AnyAsync())
        {
            return;
        }

        context.Promotions.Add(new Promotion
        {
            Code = "T17PC10",
            Name = "Ưu đãi build PC & linh kiện giảm 10%",
            DiscountType = PromotionDiscountType.Percent,
            DiscountValue = 10m,
            MinOrderValue = 5000000m,
            StartAt = DateTime.Today.AddDays(-1),
            EndAt = DateTime.Today.AddMonths(3),
            UsageLimit = 100,
            UsedCount = 0,
            Active = true
        });

        await context.SaveChangesAsync();
    }

    private static string GetSerialPrefix(string productName)
    {
        if (productName.Contains("4060 Ti", StringComparison.OrdinalIgnoreCase) && productName.StartsWith("PC", StringComparison.OrdinalIgnoreCase))
            return "PC4060TI";
        if (productName.Contains("14700K", StringComparison.OrdinalIgnoreCase))
            return "CPU14700K";
        if (productName.Contains("7800X3D", StringComparison.OrdinalIgnoreCase))
            return "CPU7800X3D";
        if (productName.Contains("4060 Ti", StringComparison.OrdinalIgnoreCase))
            return "VGA4060TI";
        if (productName.Contains("B760M", StringComparison.OrdinalIgnoreCase))
            return "MBB760M";
        if (productName.Contains("DDR5", StringComparison.OrdinalIgnoreCase))
            return "RAMDDR5";
        if (productName.Contains("KC3000", StringComparison.OrdinalIgnoreCase))
            return "SSDKC3000";
        if (productName.Contains("M27Q", StringComparison.OrdinalIgnoreCase))
            return "MONM27Q";
        return "ITEM";
    }
}
