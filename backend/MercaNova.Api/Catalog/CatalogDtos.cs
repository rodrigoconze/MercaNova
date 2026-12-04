namespace MercaNova.Api.Catalog;

/// <summary>Schema Warehouse del contrato.</summary>
public sealed record WarehouseDto(string WarehouseId, string Name, string City, string? Department, bool PickupEnabled);
