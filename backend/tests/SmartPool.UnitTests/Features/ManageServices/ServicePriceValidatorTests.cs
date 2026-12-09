using SmartPool.Application.Features.ManageServices.Commands.CreateService;
using SmartPool.Application.Features.ManageServices.Commands.UpdateService;

namespace SmartPool.UnitTests.Features.ManageServices;

public sealed class ServicePriceValidatorTests
{
    [Theory]
    [InlineData("0", true)]
    [InlineData("10000", true)]
    [InlineData("10000.00", true)]
    [InlineData("10000.50", false)]
    [InlineData("-1", false)]
    public void CatalogueRequiresNonnegativeWholeVnd(string value, bool accepted)
    {
        var price = decimal.Parse(value, System.Globalization.CultureInfo.InvariantCulture);
        var create = new CreateServiceValidator().Validate(new CreateServiceCommand
        { Name = "Synthetic price test", Price = price, StockQuantity = 2 });
        var update = new UpdateServiceValidator().Validate(new UpdateServiceCommand
        { Id = Guid.NewGuid(), Name = "Synthetic price test", Price = price });
        Assert.Equal(accepted, create.IsValid);
        Assert.Equal(accepted, update.IsValid);
        if (!accepted)
        {
            Assert.Contains(create.Errors, error => error.PropertyName == "Price");
            Assert.Contains(update.Errors, error => error.PropertyName == "Price");
        }
    }
}
