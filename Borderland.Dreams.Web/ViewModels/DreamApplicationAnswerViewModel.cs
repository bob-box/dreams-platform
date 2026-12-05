namespace Borderland.Dreams.ViewModels;

public class DreamApplicationAnswerViewModel
{
    public int FieldID { get; set; }

    public string Title { get; set; } = string.Empty;

    public string HelpText { get; set; } = string.Empty;

    public int MaxCharacters { get; set; }

    public string Value { get; set; } = string.Empty;
}
