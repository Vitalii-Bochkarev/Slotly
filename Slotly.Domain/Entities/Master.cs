namespace Slotly.Domain.Entities;

public class Master
{
    public int Id { get; set; }
    public string FirstName { get; set; } = string.Empty;
    public string LastName { get; set; } = string.Empty;
    public string? Description { get; set; }
    public bool IsActive { get; set; } = true;
    public ICollection<MasterService> MasterServices { get; set; } = new List<MasterService>();
}
