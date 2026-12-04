using System.Text.Json.Serialization;
using CommunityToolkit.Mvvm.ComponentModel;
using FlowerWms.Tsd.Helpers;

namespace FlowerWms.Tsd.Models;

public enum OrderStatus
{
    Draft = 1,
    Reserved = 2,
    Shipped = 3,
    Cancelled = 4
}

public class Order
{
    public string Id { get; set; } = string.Empty;
    public string Number { get; set; } = string.Empty;
    public OrderStatus Status { get; set; } = OrderStatus.Reserved;
    public string? CustomerId { get; set; }
    public string? CustomerName { get; set; }
    public string? Comment { get; set; }
    public List<OrderLine> Lines { get; set; } = new();
    public List<OrderBoxDto> Boxes { get; set; } = new();

    public string DisplayTitle =>
        string.IsNullOrWhiteSpace(CustomerName)
            ? $"Заказ {Number}"
            : $"{Number} — {CustomerName}";

    public OrderCache ToCache() => new()
    {
        order_id = Id,
        number = Number,
        status = (int)Status,
        customer_id = CustomerId,
        customer_name = CustomerName,
        comment = Comment,
        updated_at = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()
    };

    public static Order FromCache(
        OrderCache cache,
        List<OrderLineCache> lineCaches,
        List<OrderBoxCache>? boxCaches = null) => new()
    {
        Id = cache.order_id,
        Number = cache.number,
        Status = (OrderStatus)cache.status,
        CustomerId = cache.customer_id,
        CustomerName = cache.customer_name,
        Comment = cache.comment,
        Lines = lineCaches.Select(OrderLine.FromCache).ToList(),
        Boxes = boxCaches?.Select(OrderBoxDto.FromCache).ToList() ?? new()
    };
}

public partial class OrderLine : ObservableObject
{
    public string Id { get; set; } = string.Empty;
    public string OrderId { get; set; } = string.Empty;
    public string ProductId { get; set; } = string.Empty;
    public string ProductName { get; set; } = string.Empty;
    public string Ean13 { get; set; } = string.Empty;
    public string Grade { get; set; } = "Premium";
    public int PlannedQuantity { get; set; }
    public int ReservedQuantity { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ProgressText))]
    [NotifyPropertyChangedFor(nameof(IsCompleted))]
    [NotifyPropertyChangedFor(nameof(ProgressRatio))]
    private int _scannedQuantity;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ProgressText))]
    private int _scannedBoxesCount;

    public string GradeDisplay => Grade switch
    {
        "Premium" => "Премиум",
        "First" => "1 сорт",
        "Second" => "2 сорт",
        "Decorated" => "Декор",
        "Rejected" => "Брак",
        _ => Grade
    };

    public string ProgressText => $"{ScannedQuantity} из {PlannedQuantity} шт. ({ScannedBoxesCount} кор.)";
    public bool IsCompleted => ScannedQuantity >= PlannedQuantity && PlannedQuantity > 0;
    public double ProgressRatio => PlannedQuantity > 0 ? Math.Min(1.0, (double)ScannedQuantity / PlannedQuantity) : 0;

    public OrderLineCache ToCache() => new()
    {
        line_id = Id,
        order_id = OrderId,
        product_id = ProductId,
        product_name = ProductName,
        ean13 = Ean13,
        grade = Grade,
        planned_quantity = PlannedQuantity,
        reserved_quantity = ReservedQuantity
    };

    public static OrderLine FromCache(OrderLineCache cache) => new()
    {
        Id = cache.line_id,
        OrderId = cache.order_id,
        ProductId = cache.product_id,
        ProductName = cache.product_name,
        Ean13 = cache.ean13,
        Grade = cache.grade,
        PlannedQuantity = cache.planned_quantity,
        ReservedQuantity = cache.reserved_quantity
    };
}

// ============================================================
// DTO для десериализации JSON-ответов бэкенда (/api/customers, /api/orders)
// ============================================================

public class CustomerApiDto
{
    public Guid Id { get; set; }
    public string Name { get; set; } = string.Empty;
    public string? Inn { get; set; }
    public string? Phone { get; set; }
    public bool IsActive { get; set; }
}

public class OrderApiDto
{
    public Guid Id { get; set; }
    public string Number { get; set; } = string.Empty;
    public int Status { get; set; }
    public Guid? CustomerId { get; set; }
    public string? CustomerName { get; set; }
    public string? Comment { get; set; }
    public List<OrderLineApiDto> Lines { get; set; } = new();
    public List<OrderBoxDto> Boxes { get; set; } = new();
}

public class OrderLineApiDto
{
    public Guid Id { get; set; }
    public Guid ProductId { get; set; }
    public string ProductName { get; set; } = string.Empty;
    public string Ean13 { get; set; } = string.Empty;

    // Бэкенд может отдавать Grade как число (9, 1, 2...) или строку ("Premium"...)
    [JsonConverter(typeof(GradeJsonConverter))]
    public string Grade { get; set; } = "Premium";

    public int Quantity { get; set; }
    public int ReservedQuantity { get; set; }
    public int ShippedQuantity { get; set; }
}

public partial class OrderBoxDto : ObservableObject
{
    public Guid Id { get; set; }
    public string Barcode { get; set; } = string.Empty;
    public int BoxNumber { get; set; }
    public string ProductName { get; set; } = string.Empty;

    [JsonConverter(typeof(GradeJsonConverter))]
    public string Grade { get; set; } = "Premium";

    public int Quantity { get; set; }
    public int ReservedQuantity { get; set; }
    public string LocationCode { get; set; } = string.Empty;

    [ObservableProperty]
    private bool _isScanned;

    public int EffectiveQuantity =>
        (ReservedQuantity > 0 && ReservedQuantity < Quantity) ? ReservedQuantity : Quantity;

    public bool IsPartialReserve => ReservedQuantity > 0 && ReservedQuantity < Quantity;

    public string QuantityDisplay => IsPartialReserve
        ? $"Взять {ReservedQuantity} из {Quantity} шт. (частично)"
        : $"{Quantity} шт.";

    public OrderBoxCache ToCache(string orderId) => new()
    {
        box_id = Id.ToString(),
        order_id = orderId,
        barcode = Barcode,
        box_number = BoxNumber,
        product_name = ProductName,
        grade = Grade,
        quantity = Quantity,
        reserved_quantity = ReservedQuantity > 0 ? ReservedQuantity : Quantity,
        location_code = LocationCode
    };

    public static OrderBoxDto FromCache(OrderBoxCache cache) => new()
    {
        Id = Guid.TryParse(cache.box_id, out var g) ? g : Guid.Empty,
        Barcode = cache.barcode,
        BoxNumber = cache.box_number,
        ProductName = cache.product_name,
        Grade = cache.grade,
        Quantity = cache.quantity,
        ReservedQuantity = cache.reserved_quantity > 0 ? cache.reserved_quantity : cache.quantity,
        LocationCode = cache.location_code
    };
}

public class GradeJsonConverter : JsonConverter<string>
{
    public override string Read(ref System.Text.Json.Utf8JsonReader reader, Type typeToConvert, System.Text.Json.JsonSerializerOptions options)
    {
        if (reader.TokenType == System.Text.Json.JsonTokenType.Number)
        {
            return reader.GetInt32() switch
            {
                9 => "Premium",
                1 => "First",
                2 => "Second",
                3 => "Decorated",
                5 => "Rejected",
                var x => x.ToString()
            };
        }
        if (reader.TokenType == System.Text.Json.JsonTokenType.String)
        {
            var s = reader.GetString() ?? "Premium";
            if (int.TryParse(s, out var g))
            {
                return g switch
                {
                    9 => "Premium",
                    1 => "First",
                    2 => "Second",
                    3 => "Decorated",
                    5 => "Rejected",
                    _ => s
                };
            }
            return s;
        }
        return "Premium";
    }

    public override void Write(System.Text.Json.Utf8JsonWriter writer, string value, System.Text.Json.JsonSerializerOptions options)
        => writer.WriteStringValue(value);
}
