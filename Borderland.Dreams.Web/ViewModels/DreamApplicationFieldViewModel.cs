using System.ComponentModel.DataAnnotations;

namespace Borderland.Dreams.ViewModels;

public class DreamApplicationFieldViewModel
{
    public int ID { get; set; }

    [Required]
    [StringLength(100)]
    public string Title { get; set; } = string.Empty;

    [StringLength(500)]
    public string HelpText { get; set; } = string.Empty;

    [Range(1, 100000)]
    [Display(Name = "Maximum characters")]
    public int MaxCharacters { get; set; } = 10000;

    public int DisplayOrder { get; set; }
}
