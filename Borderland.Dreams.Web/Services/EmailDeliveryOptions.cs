namespace Borderland.Dreams.Services;

public sealed class EmailDeliveryOptions
{
    public const string SectionName = "Email";

    public bool Enabled { get; set; } = true;
}
