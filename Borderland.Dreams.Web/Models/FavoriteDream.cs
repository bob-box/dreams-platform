using System.ComponentModel.DataAnnotations;
using Borderland.Dreams.Interfaces;

namespace Borderland.Dreams.Models;

/// <summary>
/// Represents a user's private favorite bookmark on a dream.
/// </summary>
public class FavoriteDream : IAutoPopulateCreatedAtOnAdd
{
    public int ID { get; set; }
    public int DreamID { get; set; }
    public string UserID { get; set; } = null!;

    [DataType(DataType.DateTime)]
    public DateTime CreatedAtUtc { get; set; }

    public Dream Dream { get; set; } = null!;
    public User User { get; set; } = null!;
}
