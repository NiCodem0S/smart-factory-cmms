using System.ComponentModel.DataAnnotations;

namespace SmartFactoryCMMS.Api.Models
{
    public class ProductionLine
    {
        public Guid Id { get; set; } = Guid.NewGuid();

        [Required]
        [MaxLength(100)]
        public string Name { get; set; } = string.Empty;

        [Required]
        [MaxLength(50)]
        public string Status { get; set; } = "Offline";

        public int? OrderInHall { get; set; }
        public DateTime? LastStatusChangedAt { get; set; } = DateTime.UtcNow;

        public Guid? CurrentProductId { get; set; }
        public Product? CurrentProduct { get; set; }

        public Guid FactoryHallId { get; set; }
        public FactoryHall FactoryHall { get; set; } = null!;

        public bool AutoRepairEnabled { get; set; } = true;

        public ICollection<Machine> Machines { get; set; } = new List<Machine>();

        /// Updates operational status and stamps LastStatusChangedAt only on actual state transitions,
        /// preventing EF Core materialization or idempotent writes from resetting line uptime to 0.
        public bool TransitionStatus(string nextStatus, DateTime? nowUtc = null)
        {
            if (string.Equals(Status, nextStatus, StringComparison.Ordinal))
            {
                return false;
            }

            Status = nextStatus;
            LastStatusChangedAt = nowUtc ?? DateTime.UtcNow;
            return true;
        }
    }
}
