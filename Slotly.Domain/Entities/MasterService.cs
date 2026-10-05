namespace Slotly.Domain.Entities;

public class MasterService
{
    public int MasterId { get; set; }
    public Master Master { get; set; } = null!;
    public int ServiceId { get; set; }
    public Service Service { get; set; } = null!;
}
