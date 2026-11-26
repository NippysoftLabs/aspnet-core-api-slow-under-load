using Microsoft.EntityFrameworkCore;

namespace SlowApi.Data;

public sealed class Customer
{
    public int Id { get; set; }
    public required string Name { get; set; }
    public required string Email { get; set; }
    public required string Notes { get; set; }
    public List<Order> Orders { get; set; } = [];
}

public sealed class Order
{
    public int Id { get; set; }
    public int CustomerId { get; set; }
    public Customer? Customer { get; set; }
    public DateTime CreatedAt { get; set; }
    public required string Status { get; set; }
    // Money is stored in cents: SQLite has no decimal type that EF Core can sum in SQL.
    public int TotalCents { get; set; }
    // Internal data that a public API must not send: what the order cost the shop.
    public int InternalCostCents { get; set; }
    public required string Notes { get; set; }
    public required string ShippingAddress { get; set; }
}

public sealed class ShopDb(DbContextOptions<ShopDb> options) : DbContext(options)
{
    public DbSet<Customer> Customers => Set<Customer>();
    public DbSet<Order> Orders => Set<Order>();

    public static readonly string[] Statuses = ["Pending", "Paid", "Shipped", "Delivered", "Cancelled"];

    public const int CustomerCount = 500;
    public const int OrdersPerCustomer = 40;

    /// <summary>
    /// Creates the database file and fills it once with deterministic data (fixed random seed).
    /// </summary>
    public static void EnsureSeeded(ShopDb db)
    {
        db.Database.EnsureCreated();
        if (db.Customers.Any())
        {
            return;
        }

        var random = new Random(42);
        var start = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        for (int c = 1; c <= CustomerCount; c++)
        {
            var customer = new Customer
            {
                Name = $"Customer {c:D4}",
                Email = $"customer{c:D4}@example.com",
                Notes = new string('n', 400),
            };
            for (int o = 0; o < OrdersPerCustomer; o++)
            {
                int total = random.Next(1_000, 500_000);
                customer.Orders.Add(new Order
                {
                    CreatedAt = start.AddMinutes(random.Next(0, 400_000)),
                    Status = Statuses[random.Next(Statuses.Length)],
                    TotalCents = total,
                    InternalCostCents = total * 6 / 10,
                    Notes = new string('o', 400),
                    ShippingAddress = new string('a', 200),
                });
            }
            db.Customers.Add(customer);
        }
        db.SaveChanges();
        db.ChangeTracker.Clear();
    }
}
