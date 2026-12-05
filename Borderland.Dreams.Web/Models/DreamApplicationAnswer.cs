using System.ComponentModel.DataAnnotations;

namespace Borderland.Dreams.Models;

public class DreamApplicationAnswer
{
    public int ID { get; set; }

    public int DreamID { get; set; }

    public int FieldID { get; set; }

    [Required]
    public string Value { get; set; } = string.Empty;

    public Dream Dream { get; set; } = null!;

    public DreamApplicationField Field { get; set; } = null!;
}
