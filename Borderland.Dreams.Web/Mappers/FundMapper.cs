using Borderland.Dreams.Interfaces;
using Borderland.Dreams.Models;
using Borderland.Dreams.ViewModels;

namespace Borderland.Dreams.Mappers;

public class FundMapper(IMapperFacade mapper, IAppTime appTime)
{
    public FundViewModel ToViewModel(Fund model)
    {
        return new FundViewModel
        {
            ID = model.ID,
            DreamID = model.DreamID,
            UserID = model.UserID,
            FundingRoundID = model.FundingRoundID,
            Amount = model.Amount,
            CreatedAt = appTime.ToLocal(model.CreatedAtUtc),
            User = model.User is null ? null : mapper.ToViewModel(model.User)
        };
    }

    public Fund ToModel(FundViewModel vm)
    {
        return new Fund
        {
            ID = vm.ID,
            DreamID = vm.DreamID,
            UserID = vm.UserID,
            FundingRoundID = vm.FundingRoundID,
            Amount = vm.Amount,
        };
    }
}