using MediatR;
using SmartPool.Application.Features.AccessControlPool.Contracts;
using SmartPool.Application.Interfaces.Repositories;

namespace SmartPool.Application.Features.AccessControlPool.Commands.UpdatePoolOperationalConfig
{
    public sealed class UpdatePoolOperationalConfigHandler
        : IRequestHandler<UpdatePoolOperationalConfigCommand, PoolOperationalConfigActionResponse>
    {
        private readonly IPoolAccessOperations _operations;

        public UpdatePoolOperationalConfigHandler(IPoolAccessOperations operations)
        {
            _operations = operations;
        }

        public Task<PoolOperationalConfigActionResponse> Handle(
            UpdatePoolOperationalConfigCommand request,
            CancellationToken cancellationToken)
        {
            return _operations.UpdateOperationalConfigAsync(request, cancellationToken);
        }
    }
}
