using MediatR;
using SmartPool.Application.Features.AccessControlPool.Contracts;
using SmartPool.Application.Interfaces.Repositories;

namespace SmartPool.Application.Features.AccessControlPool.Commands.TogglePoolMaintenance
{
    public sealed class TogglePoolMaintenanceHandler
        : IRequestHandler<TogglePoolMaintenanceCommand, PoolOperationalConfigActionResponse>
    {
        private readonly IPoolAccessOperations _operations;

        public TogglePoolMaintenanceHandler(IPoolAccessOperations operations)
        {
            _operations = operations;
        }

        public Task<PoolOperationalConfigActionResponse> Handle(
            TogglePoolMaintenanceCommand request,
            CancellationToken cancellationToken)
        {
            return _operations.ToggleMaintenanceAsync(request.Status, request.Reason, request.AdminName, cancellationToken);
        }
    }
}
