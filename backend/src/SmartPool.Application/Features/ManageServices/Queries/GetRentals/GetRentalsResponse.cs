namespace SmartPool.Application.Features.ManageServices.Queries.GetRentals
{
    public sealed class GetRentalsResponse
    {
        public Guid Id { get; set; }
        public Guid OrderId { get; set; }
        public Guid ProductId { get; set; }
        public string ProductName { get; set; } = string.Empty;
        public DateTime? RentTime { get; set; }
        public DateTime? ReturnTime { get; set; }
        public decimal? DepositAmount { get; set; }
        public decimal RentalFeeTotal { get; set; }
        public string Status { get; set; } = string.Empty;
        public string? OrderStatus { get; set; }
        public string? CustomerName { get; set; }
        public string? CustomerPhone { get; set; }
        public int Quantity { get; set; }
        public int ReturnedQuantity { get; set; }
        public int OutstandingQuantity { get; set; }
        public int DamagedQuantity { get; set; }
        public int LostQuantity { get; set; }
        public int ResolvedQuantity { get; set; }
        public bool CollectionVerified { get; set; }
        public Guid? NextRentalId { get; set; }
        public List<Guid> OutstandingRentalIds { get; set; } = [];
    }
}
