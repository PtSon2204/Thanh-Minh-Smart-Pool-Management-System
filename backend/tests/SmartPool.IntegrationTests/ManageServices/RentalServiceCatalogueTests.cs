using SmartPool.Infrastructure.Persistence.Repositories.Services;
using AutoMapper;
using FluentValidation;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using SmartPool.Application.Features.ManageServices;
using SmartPool.Application.Features.ManageServices.Commands.QuoteRental;
using SmartPool.Application.Features.ManageServices.Payments;
using SmartPool.Application.Features.ManageServices.Commands.CheckoutRental;
using SmartPool.Application.Features.ManageServices.Commands.CreateService;
using SmartPool.Application.Features.ManageServices.Commands.ReturnRentalQuantity;
using SmartPool.Application.Features.ManageServices.Mapping;
using SmartPool.Application.Features.ManageServices.Queries.GetInventoryHistory;
using SmartPool.Application.Features.ManageServices.Queries.GetServices;
using SmartPool.Domain.Entities;
using SmartPool.Infrastructure.Persistence;
using SmartPool.Infrastructure.Persistence.DbContext;
using SmartPool.Infrastructure.Persistence.Repositories;

namespace SmartPool.IntegrationTests.ManageServices;

public sealed class RentalServiceCatalogueTests
{
    [Fact]
    public async Task FractionalCataloguePriceRejectsCreateAndUpdateWithoutPartialWrites()
    {
        var options = await IntegrationTestDatabase.CreateOptionsAsync();
        await using var context = new SmartPoolDbContext(options);
        var name = $"Fractional catalogue {Guid.NewGuid():N}";
        var mapper = CreateMapper();
        var create = CreateHandler(context, mapper);
        await Assert.ThrowsAsync<ValidationException>(() => create.Handle(new()
        { Name = name, Price = 10000.5m, StockQuantity = 3 }, default));
        Assert.False(await context.Products.AnyAsync(x => x.Name == name));
        var valid = await create.Handle(new() { Name = name, Price = 10000m, StockQuantity = 3 }, default);
        try
        {
            var update = new SmartPool.Application.Features.ManageServices.Commands.UpdateService.UpdateServiceHandler(
                new ServiceOperations(context, mapper, TimeProvider.System, Options.Create(new SePayOptions())),
                new SmartPool.Application.Features.ManageServices.Commands.UpdateService.UpdateServiceValidator());
            await Assert.ThrowsAsync<ValidationException>(() => update.Handle(new()
            { Id = valid.Id, Name = "Must not save", Price = 10000.5m }, default));
            var stored = await context.Products.AsNoTracking().SingleAsync(x => x.Id == valid.Id);
            Assert.Equal(name, stored.Name);
            Assert.Equal(10000m, stored.Price);
            Assert.Equal(3, stored.StockQuantity);
        }
        finally
        {
            await context.Products.Where(x => x.Id == valid.Id).ExecuteDeleteAsync();
        }
    }

    [Fact]
    public async Task NullActiveLegacyProductIsExcludedFromRentableCatalogueAndRejectedByQuote()
    {
        var options = await IntegrationTestDatabase.CreateOptionsAsync();
        await using var context = new SmartPoolDbContext(options);
        var mapper = CreateMapper();
        var prefix = $"Legacy null-active {Guid.NewGuid():N}";
        var now = DateTime.UtcNow;
        var active = new Product { Id = Guid.NewGuid(), Name = $"{prefix} active", Price = 10000m, StockQuantity = 3, IsActive = true, IsDeleted = false, CreatedAt = now, UpdatedAt = now };
        var inactive = new Product { Id = Guid.NewGuid(), Name = $"{prefix} inactive", Price = 10000m, StockQuantity = 3, IsActive = true, IsDeleted = false, CreatedAt = now, UpdatedAt = now };
        var legacy = new Product { Id = Guid.NewGuid(), Name = $"{prefix} legacy", Price = 10000m, StockQuantity = 3, IsActive = true, IsDeleted = false, CreatedAt = now, UpdatedAt = now };
        context.Products.AddRange(active, inactive, legacy);
        await context.SaveChangesAsync();
        // The column default is true; force the legacy states through an update, as real legacy rows hold them.
        await context.Products.Where(x => x.Id == inactive.Id).ExecuteUpdateAsync(update => update.SetProperty(x => x.IsActive, false));
        await context.Products.Where(x => x.Id == legacy.Id).ExecuteUpdateAsync(update => update.SetProperty(x => x.IsActive, (bool?)null));
        Assert.Null(await context.Products.AsNoTracking().Where(x => x.Id == legacy.Id).Select(x => x.IsActive).SingleAsync());
        Assert.False(await context.Products.AsNoTracking().Where(x => x.Id == inactive.Id).Select(x => x.IsActive).SingleAsync());
        try
        {
            var operations = new ServiceOperations(context, mapper, TimeProvider.System, Options.Create(new SePayOptions()));
            var listed = await new GetServicesHandler(operations, new GetServicesValidator())
                .Handle(new GetServicesQuery { SearchTerm = prefix, IsActive = true }, default);
            Assert.Contains(listed.Items, item => item.Id == active.Id);
            Assert.DoesNotContain(listed.Items, item => item.Id == inactive.Id);
            Assert.DoesNotContain(listed.Items, item => item.Id == legacy.Id);
            await Assert.ThrowsAsync<ServiceConflictException>(() => operations.QuoteRentalAsync(
                new QuoteRentalCommand { Items = [new() { ProductId = legacy.Id, Quantity = 1 }] }, default));
        }
        finally
        {
            await context.Products.Where(x => x.Id == active.Id || x.Id == inactive.Id || x.Id == legacy.Id).ExecuteDeleteAsync();
        }
    }

    [Fact]
    public async Task NewlyCreatedRentalItemCanBeListedRentedAndReturnedWithItsInitialQuantity()
    {
        var options = await IntegrationTestDatabase.CreateOptionsAsync();
        await using var context = new SmartPoolDbContext(options);
        var mapper = CreateMapper();
        var name = $"Rental catalogue {Guid.NewGuid():N}";
        var handler = CreateHandler(context, mapper);

        try
        {
            var created = await handler.Handle(new CreateServiceCommand
            {
                Name = $" {name} ", Price = 20000m, StockQuantity = 5
            }, default);
            var operatorId = await context.Users.Select(user => user.Id).FirstAsync();
            var operations = new ServiceOperations(context, mapper, TimeProvider.System, Options.Create(new SePayOptions()));
            var listed = await new GetServicesHandler(operations, new GetServicesValidator())
                .Handle(new GetServicesQuery { SearchTerm = name, IsActive = true }, default);

            Assert.Equal(name, Assert.Single(listed.Items).Name);
            Assert.Equal(5, created.StockQuantity);
            var checkout = await operations.CheckoutRentalAsync(new CheckoutRentalCommand
            {
                RequestId = Guid.NewGuid(),
                CustomerName = "QA customer",
                CustomerPhone = "0900000000",
                CollectionConfirmed = true,
                OperatorId = operatorId,
                Items = [new() { ProductId = created.Id, Quantity = 2, ExpectedUnitPrice = 20000m }]
            }, default);

            Assert.Equal(40000m, checkout.FinalAmount);
            Assert.Equal(2, checkout.Rentals.Count);
            Assert.All(checkout.Rentals, rental => Assert.Equal(20000m, rental.DepositAmount));
            Assert.Equal(3, await context.Products.AsNoTracking().Where(item => item.Id == created.Id)
                .Select(item => item.StockQuantity).SingleAsync());

            var returned = await operations.ReturnRentalQuantityAsync(new ReturnRentalQuantityCommand
            {
                RequestId = Guid.NewGuid(),
                OrderId = checkout.OrderId,
                ProductId = created.Id,
                OperatorId = operatorId,
                SettlementConfirmed = true,
                RentalIds = checkout.Rentals.Select(rental => rental.Id).ToList()
            }, default);
            Assert.Equal(5, returned.StockQuantity);
            Assert.Equal(0, returned.OutstandingQuantity);

            var history = await operations.GetInventoryHistoryAsync(new GetInventoryHistoryQuery
                { ServiceId = created.Id }, default);
            Assert.Equal(2, history.TotalCount);
            Assert.Contains(history.Items, log => log.ChangeType == "RentalCheckout" && log.Quantity == -2);
            Assert.Contains(history.Items, log => log.ChangeType == "RentalReturn" && log.Quantity == 2);
        }
        finally
        {
            await using var cleanup = new SmartPoolDbContext(options);
            var products = cleanup.Products.Where(product => product.Name == name).Select(product => product.Id);
            var orders = await cleanup.Rentals.Where(rental => products.Contains(rental.ProductId))
                .Select(rental => rental.OrderId).Distinct().ToArrayAsync();
            await cleanup.InventoryLogs.Where(log => products.Contains(log.ProductId)).ExecuteDeleteAsync();
            await cleanup.Rentals.Where(rental => products.Contains(rental.ProductId)).ExecuteDeleteAsync();
            await cleanup.RentalTransactions.Where(transaction => orders.Contains(transaction.OrderId)).ExecuteDeleteAsync();
            await cleanup.Payments.Where(payment => orders.Contains(payment.OrderId)).ExecuteDeleteAsync();
            await cleanup.OrderDetails.Where(detail => orders.Contains(detail.OrderId)).ExecuteDeleteAsync();
            await cleanup.Orders.Where(order => orders.Contains(order.Id)).ExecuteDeleteAsync();
            await cleanup.Products.Where(product => product.Name == name).ExecuteDeleteAsync();
        }
    }

    [Fact]
    public async Task NegativeInitialQuantityDoesNotCreateARentalItem()
    {
        var options = await IntegrationTestDatabase.CreateOptionsAsync();
        await using var context = new SmartPoolDbContext(options);
        var name = $"Invalid rental {Guid.NewGuid():N}";
        await Assert.ThrowsAsync<ValidationException>(() => CreateHandler(context, CreateMapper()).Handle(
            new CreateServiceCommand { Name = name, Price = 10000m, StockQuantity = -1 }, default));
        Assert.False(await context.Products.AnyAsync(product => product.Name == name));
    }

    private static IMapper CreateMapper() => new MapperConfiguration(configuration =>
        configuration.AddProfile<ServiceMappingProfile>(), NullLoggerFactory.Instance).CreateMapper();

    private static CreateServiceHandler CreateHandler(SmartPoolDbContext context, IMapper mapper) => new(
        new ServiceOperations(context, mapper, TimeProvider.System, Options.Create(new SePayOptions())), new CreateServiceValidator());
}
