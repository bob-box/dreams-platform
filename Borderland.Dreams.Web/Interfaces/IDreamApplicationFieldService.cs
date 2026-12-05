using Borderland.Dreams.ViewModels;

namespace Borderland.Dreams.Interfaces;

public interface IDreamApplicationFieldService
{
    Task<IReadOnlyList<DreamApplicationFieldViewModel>> GetAll();
    Task<DreamApplicationFieldViewModel?> GetById(int id);
    Task Create(DreamApplicationFieldViewModel viewModel);
    Task<bool> Update(DreamApplicationFieldViewModel viewModel);
    Task<bool> Delete(int id);
    Task<bool> Move(int id, int direction);
}
