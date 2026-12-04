using MercaNova.Api.Checkout;

namespace MercaNova.Tests.Unit.Checkout;

/// <summary>Datos mínimos del checkout (RF-11): cliente y envío o retiro.</summary>
public class CheckoutRequestValidatorTests
{
    private static readonly CustomerInput ValidCustomer = new("Ana Pérez", "ana@example.com", "+598 99 123 456");

    private static CheckoutRequest Shipping(CustomerInput? customer = null, string? street = "Av. 18 de Julio 1234") =>
        new(customer ?? ValidCustomer, new FulfillmentInput("SHIPPING", new ShippingAddressInput(street, "Montevideo", null, null), null));

    [Fact]
    public void Validate_ValidShipping_ReturnsTrimmedValues()
    {
        var request = Shipping(new CustomerInput("  Ana Pérez ", " ana@example.com ", "099123456"));

        var (value, errors) = CheckoutRequestValidator.Validate(request);

        Assert.Empty(errors);
        Assert.NotNull(value);
        Assert.Equal("Ana Pérez", value.Customer.FullName);
        Assert.Equal("ana@example.com", value.Customer.Email);
        Assert.Equal(FulfillmentMethod.Shipping, value.Method);
        Assert.Equal("Av. 18 de Julio 1234", value.ShippingAddress?.Street);
        Assert.Null(value.PickupWarehouseId);
    }

    [Fact]
    public void Validate_ValidPickup_IgnoresShippingAddress()
    {
        var request = new CheckoutRequest(
            ValidCustomer, new FulfillmentInput("PICKUP", new ShippingAddressInput("Calle 1", null, null, null), "WH-MVD-CEN"));

        var (value, errors) = CheckoutRequestValidator.Validate(request);

        Assert.Empty(errors);
        Assert.Equal(FulfillmentMethod.Pickup, value!.Method);
        Assert.Equal("WH-MVD-CEN", value.PickupWarehouseId);
        Assert.Null(value.ShippingAddress);
    }

    [Fact]
    public void Validate_NullRequest_ReportsEveryRequiredField()
    {
        var (value, errors) = CheckoutRequestValidator.Validate(null);

        Assert.Null(value);
        Assert.Equal(
            ["customer.email", "customer.fullName", "customer.phone", "fulfillment.method"],
            errors.Keys.Order(StringComparer.Ordinal));
    }

    [Theory]
    [InlineData("ana")]
    [InlineData("ana@")]
    [InlineData("ana@example")]
    [InlineData("Ana <ana@example.com>")]
    [InlineData("ana @example.com")]
    public void Validate_InvalidEmail_ReportsEmail(string email)
    {
        var (_, errors) = CheckoutRequestValidator.Validate(Shipping(ValidCustomer with { Email = email }));

        Assert.Equal(["customer.email"], errors.Keys);
    }

    [Theory]
    [InlineData("12345")]       // menos de 6 dígitos
    [InlineData("099-ABC-123")] // letras
    [InlineData("+ - ( ) 12")]
    public void Validate_InvalidPhone_ReportsPhone(string phone)
    {
        var (_, errors) = CheckoutRequestValidator.Validate(Shipping(ValidCustomer with { Phone = phone }));

        Assert.Equal(["customer.phone"], errors.Keys);
    }

    [Theory]
    [InlineData("A")]
    [InlineData("   ")]
    public void Validate_TooShortName_ReportsFullName(string name)
    {
        var (_, errors) = CheckoutRequestValidator.Validate(Shipping(ValidCustomer with { FullName = name }));

        Assert.Equal(["customer.fullName"], errors.Keys);
    }

    [Fact]
    public void Validate_NameAtMaxLength_IsValid()
    {
        var name = new string('a', CheckoutRequestValidator.FullNameMax);

        var (_, errors) = CheckoutRequestValidator.Validate(Shipping(ValidCustomer with { FullName = name }));

        Assert.Empty(errors);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("ab")]
    public void Validate_ShippingWithoutValidStreet_ReportsStreet(string? street)
    {
        var (_, errors) = CheckoutRequestValidator.Validate(Shipping(street: street));

        Assert.Equal(["fulfillment.shippingAddress.street"], errors.Keys);
    }

    [Fact]
    public void Validate_PickupWithoutWarehouse_ReportsWarehouse()
    {
        var request = new CheckoutRequest(ValidCustomer, new FulfillmentInput("PICKUP", null, " "));

        var (_, errors) = CheckoutRequestValidator.Validate(request);

        Assert.Equal(["fulfillment.pickupWarehouseId"], errors.Keys);
    }

    [Theory]
    [InlineData("shipping")]
    [InlineData("DELIVERY")]
    public void Validate_UnknownMethod_ReportsMethod(string method)
    {
        var request = new CheckoutRequest(ValidCustomer, new FulfillmentInput(method, null, null));

        var (_, errors) = CheckoutRequestValidator.Validate(request);

        Assert.Equal(["fulfillment.method"], errors.Keys);
    }
}
