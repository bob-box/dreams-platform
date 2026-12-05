using Borderland.Dreams.Models;
using Borderland.Dreams.ViewModels;

namespace Borderland.Dreams.Mappers;

public class DreamApplicationFieldMapper
{
    public DreamApplicationFieldViewModel ToViewModel(DreamApplicationField model)
    {
        return new DreamApplicationFieldViewModel
        {
            ID = model.ID,
            Title = model.Title,
            HelpText = model.HelpText,
            MaxCharacters = model.MaxCharacters,
            DisplayOrder = model.DisplayOrder
        };
    }
}
