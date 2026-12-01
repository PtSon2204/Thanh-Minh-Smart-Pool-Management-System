using MediatR;
using SmartPool.Application.Interfaces.Repositories;

namespace SmartPool.Application.Features.AccessControlPool.Queries.GetPoolLiveStatus
{
    public sealed class GetPoolLiveStatusHandler : IRequestHandler<GetPoolLiveStatusQuery, PoolLiveStatusResponse>
    {
        private readonly IPoolAccessOperations _operations;

        public GetPoolLiveStatusHandler(IPoolAccessOperations operations)
        {
            _operations = operations;
        }

        public Task<PoolLiveStatusResponse> Handle(GetPoolLiveStatusQuery request, CancellationToken cancellationToken)
        {
            return _operations.GetLiveStatusAsync(cancellationToken);
        }
    }
}
