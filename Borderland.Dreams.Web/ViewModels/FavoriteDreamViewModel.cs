using System.ComponentModel.DataAnnotations;
using Borderland.Dreams.Enums;

namespace Borderland.Dreams.ViewModels;

/// <summary>
/// View model for displaying a user's favorited dream in their profile area.
/// </summary>
public class FavoriteDreamViewModel
{
    public int DreamID { get; set; }
    public string DreamName { get; set; } = string.Empty;
    public DreamStatus Status { get; set; }
    public string CloudName { get; set; } = string.Empty;
    public string CloudSlug { get; set; } = string.Empty;

    [DataType(DataType.DateTime)]
    [DisplayFormat(DataFormatString = "{0:yyyy-MM-dd HH:mm}", ApplyFormatInEditMode = true)]
    public DateTime FavoritedAt { get; set; }
}
