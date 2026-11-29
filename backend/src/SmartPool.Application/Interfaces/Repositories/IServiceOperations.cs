using SmartPool.Application.Common.Models;
using SmartPool.Application.Features.ManageServices.Commands.AdjustStock;
using SmartPool.Application.Features.ManageServices.Commands.CheckoutRental;
using SmartPool.Application.Features.ManageServices.Commands.CreateService;
using SmartPool.Application.Features.ManageServices.Commands.QuoteRental;
using SmartPool.Application.Features.ManageServices.Commands.ReturnRental;
using SmartPool.Application.Features.ManageServices.Commands.ReturnRentalQuantity;
using SmartPool.Application.Features.ManageServices.Commands.SetServiceStatus;
using SmartPool.Application.Features.ManageServices.Commands.UpdateService;
using SmartPool.Application.Features.ManageServices.Queries.GetInventoryHistory;
using SmartPool.Application.Features.ManageServices.Queries.GetRentals;
using SmartPool.Application.Features.ManageServices.Queries.GetRentalDetails;
using SmartPool.Application.Features.ManageServices.Queries.GetServices;
using SmartPool.Application.Features.ManageServices.Payments;
using SmartPool.Application.Features.ManageServices;

namespace SmartPool.Application.Interfaces.Repositories
{

public interface IServiceOperations
{
    Task<PagedResponse<RentalCustomerOption>> SearchRentalCustomersAsync(SearchRentalCustomersQuery query, CancellationToken cancellationToken);
    Task<PagedResponse<AccountRentalItem>> GetAccountRentalsAsync(GetAccountRentalsQuery query, CancellationToken cancellationToken);
    Task<CreateServiceResponse> CreateServiceAsync(CreateServiceCommand command, CancellationToken cancellationToken);
    Task<PagedResponse<GetServicesResponse>> GetServicesAsync(GetServicesQuery query, CancellationToken cancellationToken);
    Task<UpdateServiceResponse> UpdateServiceAsync(UpdateServiceCommand command, CancellationToken cancellationToken);
    Task<SetServiceStatusResponse> SetServiceStatusAsync(SetServiceStatusCommand command, CancellationToken cancellationToken);
    Task<AdjustStockResponse> AdjustStockAsync(AdjustStockCommand command, CancellationToken cancellationToken);
    Task<PagedResponse<GetInventoryHistoryResponse>> GetInventoryHistoryAsync(GetInventoryHistoryQuery query, CancellationToken cancellationToken);
    Task<PagedResponse<GetRentalsResponse>> GetRentalsAsync(GetRentalsQuery query, CancellationToken cancellationToken);
    Task<GetRentalDetailsResponse> GetRentalDetailsAsync(GetRentalDetailsQuery query, CancellationToken cancellationToken);
    Task<CheckoutRentalResponse> CheckoutRentalAsync(CheckoutRentalCommand command, CancellationToken cancellationToken);
    Task<QuoteRentalResponse> QuoteRentalAsync(QuoteRentalCommand command, CancellationToken cancellationToken);
    Task<ReturnRentalResponse> ReturnRentalAsync(ReturnRentalCommand command, CancellationToken cancellationToken);
    Task<ReturnRentalQuantityResponse> ReturnRentalQuantityAsync(ReturnRentalQuantityCommand command, CancellationToken cancellationToken);
    Task<RentalPaymentStatusResponse> CreateQrAsync(CreateRentalQrCommand command, CancellationToken cancellationToken);
    Task<RentalPaymentStatusResponse> GetPaymentAsync(Guid id, CancellationToken cancellationToken);
    Task<PagedResponse<RentalPaymentStatusResponse>> ListPaymentsAsync(int pageIndex, int pageSize, CancellationToken cancellationToken);
    Task<CheckoutRentalResponse> IssuePaymentAsync(Guid id, Guid operatorId, CancellationToken cancellationToken);
    Task<RentalPaymentStatusResponse> CancelPaymentAsync(Guid id, Guid operatorId, CancellationToken cancellationToken);
    Task ExpirePaymentsAsync(CancellationToken cancellationToken);
    Task<BankTransferResult> ApplyTransferAsync(BankTransferEvent transfer, CancellationToken cancellationToken);
}
}
