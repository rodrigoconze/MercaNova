using System.Net.Mail;

namespace MercaNova.Api.Checkout;

/// <summary>Datos del checkout ya validados y normalizados (sin espacios sobrantes).</summary>
public sealed record ValidCheckout(
    CustomerInfo Customer,
    FulfillmentMethod Method,
    ShippingAddress? ShippingAddress,
    string? PickupWarehouseId);

/// <summary>
/// Validación de forma del checkout (RF-11). Que la sucursal de retiro exista y admita retiro se
/// verifica en el servicio, contra la base. Las claves de error siguen la ruta del campo en el JSON.
/// </summary>
public static class CheckoutRequestValidator
{
    public const int FullNameMin = 2;
    public const int FullNameMax = 120;
    public const int EmailMax = 254;
    public const int PhoneMin = 6;
    public const int PhoneMax = 30;
    public const int StreetMin = 3;
    public const int StreetMax = 200;
    public const int PlaceMax = 100;
    public const int NotesMax = 500;

    public static (ValidCheckout? Value, Dictionary<string, string[]> Errors) Validate(CheckoutRequest? request)
    {
        var errors = new Dictionary<string, string[]>();

        var fullName = Clean(request?.Customer?.FullName);
        if (fullName is null || fullName.Length is < FullNameMin or > FullNameMax)
        {
            errors["customer.fullName"] = [$"Ingresá tu nombre (entre {FullNameMin} y {FullNameMax} caracteres)."];
        }

        var email = Clean(request?.Customer?.Email);
        if (email is null || !IsEmail(email))
        {
            errors["customer.email"] = ["Ingresá un email válido."];
        }

        var phone = Clean(request?.Customer?.Phone);
        if (phone is null || phone.Length is < PhoneMin or > PhoneMax || !IsPhone(phone))
        {
            errors["customer.phone"] = [$"Ingresá un teléfono válido (al menos {PhoneMin} dígitos y hasta {PhoneMax} caracteres; se admiten espacios, +, - y paréntesis)."];
        }

        var fulfillment = request?.Fulfillment;
        FulfillmentMethod? method = Clean(fulfillment?.Method) switch
        {
            FulfillmentMethodNames.Shipping => FulfillmentMethod.Shipping,
            FulfillmentMethodNames.Pickup => FulfillmentMethod.Pickup,
            _ => null,
        };

        ShippingAddress? address = null;
        string? pickupWarehouseId = null;
        switch (method)
        {
            case null:
                errors["fulfillment.method"] = ["Elegí envío (SHIPPING) o retiro en sucursal (PICKUP)."];
                break;

            case FulfillmentMethod.Shipping:
                address = ValidateAddress(fulfillment!.ShippingAddress, errors);
                break;

            case FulfillmentMethod.Pickup:
                pickupWarehouseId = Clean(fulfillment!.PickupWarehouseId);
                if (pickupWarehouseId is null)
                {
                    errors["fulfillment.pickupWarehouseId"] = ["Elegí la sucursal de retiro."];
                }

                break;
        }

        if (errors.Count > 0)
        {
            return (null, errors);
        }

        var customer = new CustomerInfo { FullName = fullName!, Email = email!, Phone = phone! };
        return (new ValidCheckout(customer, method!.Value, address, pickupWarehouseId), errors);
    }

    private static ShippingAddress? ValidateAddress(ShippingAddressInput? input, Dictionary<string, string[]> errors)
    {
        const string prefix = "fulfillment.shippingAddress.";
        var street = Clean(input?.Street);
        var city = Clean(input?.City);
        var department = Clean(input?.Department);
        var notes = Clean(input?.Notes);

        if (street is null || street.Length is < StreetMin or > StreetMax)
        {
            errors[prefix + "street"] = [$"Ingresá la dirección de envío (entre {StreetMin} y {StreetMax} caracteres)."];
        }

        if (city?.Length > PlaceMax)
        {
            errors[prefix + "city"] = [$"La ciudad admite hasta {PlaceMax} caracteres."];
        }

        if (department?.Length > PlaceMax)
        {
            errors[prefix + "department"] = [$"El departamento admite hasta {PlaceMax} caracteres."];
        }

        if (notes?.Length > NotesMax)
        {
            errors[prefix + "notes"] = [$"Las notas admiten hasta {NotesMax} caracteres."];
        }

        return street is null ? null : new ShippingAddress { Street = street, City = city, Department = department, Notes = notes };
    }

    private static string? Clean(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static bool IsEmail(string value) =>
        value.Length <= EmailMax
        && MailAddress.TryCreate(value, out var address)
        && address.Address == value
        && address.Host.Contains('.', StringComparison.Ordinal)
        && !address.Host.EndsWith('.');

    private static bool IsPhone(string value) =>
        value.Count(char.IsAsciiDigit) >= PhoneMin
        && value.All(c => char.IsAsciiDigit(c) || c is ' ' or '+' or '-' or '(' or ')');
}
