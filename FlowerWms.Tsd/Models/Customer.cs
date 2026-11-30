using FlowerWms.Tsd.Helpers;

namespace FlowerWms.Tsd.Models;

public class Customer
{
    public string Id { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string? Inn { get; set; }
    public string? Phone { get; set; }
    public bool IsActive { get; set; } = true;

    public string DisplayName => string.IsNullOrWhiteSpace(Inn) ? Name : $"{Name} (ИНН {Inn})";

    public static Customer FromCache(CustomerCache cache) => new()
    {
        Id = cache.customer_id,
        Name = cache.name,
        Inn = cache.inn,
        Phone = cache.phone,
        IsActive = cache.is_active == 1
    };

    public CustomerCache ToCache() => new()
    {
        customer_id = Id,
        name = Name,
        inn = Inn,
        phone = Phone,
        is_active = IsActive ? 1 : 0,
        updated_at = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()
    };
}