using Borderland.Dreams.Interfaces;
using Borderland.Dreams.Models;
using Borderland.Dreams.ViewModels;

namespace Borderland.Dreams.Mappers;

public class DreamMapper(IMapperFacade mapper, IAppTime appTime)
{
    public DreamViewModel ToViewModel(Dream model)
    {
        return new DreamViewModel
        {
            ID = model.ID,
            Name = model.Name,
            CreatedAt = appTime.ToLocal(model.CreatedAtUtc),
            Status = model.Status,
            BudgetItems = mapper.ToViewModels(model.BudgetItems),
            CloudID = model.CloudID,
            Funds = mapper.ToViewModels(model.Funds),
            Comments = mapper.ToViewModels(model.Comments),
            Expenses = mapper.ToViewModels(model.Expenses),
            Tags = mapper.ToViewModels(model.Tags),
            Dreamers = mapper.ToViewModels(model.Dreamers),
            Images = model.Images
                .Where(image => !image.IsPendingDeletion)
                .OrderBy(image => image.DisplayOrder)
                .ThenBy(image => image.ID)
                .Select(image => new DreamImageViewModel
                {
                    ID = image.ID,
                    StoragePath = image.StoragePath,
                    DisplayOrder = image.DisplayOrder
                })
                .ToList(),
            ApplicationAnswers = (model.Cloud?.DreamApplicationFields ?? [])
                .OrderBy(field => field.DisplayOrder)
                .ThenBy(field => field.ID)
                .Select(field => new DreamApplicationAnswerViewModel
                {
                    FieldID = field.ID,
                    Title = field.Title,
                    HelpText = field.HelpText,
                    MaxCharacters = field.MaxCharacters,
                    Value = model.ApplicationAnswers
                        .FirstOrDefault(answer => answer.FieldID == field.ID)?.Value ?? string.Empty
                })
                .ToList()
        };
    }

    public Dream ToModel(DreamViewModel vm)
    {
        return new Dream
        {
            ID = vm.ID,
            Name = vm.Name,
            Status = vm.Status,
            BudgetItems = mapper.ToModels(vm.BudgetItems),
            CloudID = vm.CloudID,
            Funds = mapper.ToModels(vm.Funds),
            Comments = mapper.ToModels(vm.Comments),
            Expenses = mapper.ToModels(vm.Expenses),
            Tags = mapper.ToModels(vm.Tags),
            Dreamers = mapper.ToModels(vm.Dreamers)
        };
    }
}