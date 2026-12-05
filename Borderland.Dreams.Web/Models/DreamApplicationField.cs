using System.ComponentModel.DataAnnotations;

namespace Borderland.Dreams.Models;

public class DreamApplicationField
{
    public int ID { get; set; }

    public int CloudID { get; set; }

    [Required]
    [MaxLength(100)]
    public string Title { get; set; } = string.Empty;

    [MaxLength(500)]
    public string HelpText { get; set; } = string.Empty;

    public int MaxCharacters { get; set; }

    public int DisplayOrder { get; set; }

    public Cloud Cloud { get; set; } = null!;

    public ICollection<DreamApplicationAnswer> Answers { get; set; } = [];
}
