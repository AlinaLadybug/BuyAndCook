using BuyAndCook.Domain.Models;

namespace BuyAndCook.Application.Abstractions
{
    public interface IMenuProvider
    {
        Task<IReadOnlyList<Menu>> GetMenusAsync();
    }
}
