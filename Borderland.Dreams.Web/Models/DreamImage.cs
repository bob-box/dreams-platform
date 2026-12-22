namespace Borderland.Dreams.Models;

public class DreamImage
{
    public int ID { get; set; }
    public int DreamID { get; set; }
    public Dream Dream { get; set; } = null!;
    public required string StoragePath { get; set; }
    public int DisplayOrder { get; set; }
    public bool IsPendingDeletion { get; set; }
}
