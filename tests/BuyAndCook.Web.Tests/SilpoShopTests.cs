using System.Text.Json;
using BuyAndCook.Domain.Models;
using BuyAndCook.Web.Silpo;

namespace BuyAndCook.Web.Tests;

public class SilpoShopTests
{
    private const string User = "user";
    private readonly RecordingMcp _mcp = new();
    private readonly SilpoShop _shop;

    public SilpoShopTests() => _shop = new SilpoShop(_mcp);

    private async Task<SilpoCart> CreateCartAsync(string user = User)
    {
        var address = (await _shop.FindAddressAsync(user, "Київ, Тестова, 1")).Single();
        var option = (await _shop.GetDeliveryOptionsAsync(user, address)).First();
        var slot = (await _shop.GetSlotsAsync(user, option.BranchId!, option.Type)).First();
        return await _shop.SetDeliveryAsync(user, null, address, option.Type, null, option.BranchId!, slot);
    }

    private async Task<ProductChoice> FindAsync(SilpoCart cart, string name) =>
        (await _shop.FindProductsAsync(User, cart, IngredientNeeds.Build(new[] { new Ingredient(name, 300, "г") })))[0][0];

    [Fact]
    public async Task A_new_guest_gets_a_ready_cart()
    {
        Assert.Null(await _shop.GetCartAsync(User));
        var cart = await CreateCartAsync();
        Assert.True(cart.IsReady);
        Assert.Equal("Київ, вулиця Тестова, 1", cart.AddressText);
    }

    [Fact]
    public async Task Adding_keeps_what_is_already_in_the_cart()
    {
        var cart = await CreateCartAsync();
        var (rice, carrot) = (await FindAsync(cart, "Рис"), await FindAsync(cart, "Морква"));
        await _shop.AddAsync(User, cart, new[] { new CartAddition(rice.Product, 3, false) });

        var result = await _shop.AddAsync(User, cart, new[] { new CartAddition(rice.Product, 1, false), new CartAddition(carrot.Product, carrot.Quantity, false) });

        Assert.Equal(1, result.Added);
        Assert.Equal(rice.Product.Name, Assert.Single(result.AlreadyInCart));
        Assert.Equal(3, result.Cart.Lines.Single(line => line.ProductId == rice.Product.Id).Quantity);
        Assert.Equal(0.4m, result.Cart.Lines.Single(line => line.ProductId == carrot.Product.Id).Quantity);
    }

    [Fact]
    public async Task Confirmed_increase_adds_to_the_current_quantity()
    {
        var cart = await CreateCartAsync();
        var rice = await FindAsync(cart, "Рис");
        cart = (await _shop.AddAsync(User, cart, new[] { new CartAddition(rice.Product, 3, false) })).Cart;
        var result = await _shop.AddAsync(User, cart, new[] { new CartAddition(rice.Product, 1, true) });
        Assert.Equal(4, result.Cart.Lines.Single().Quantity);
        Assert.Empty(result.Failed);
    }

    [Fact]
    public async Task Nothing_is_written_when_the_reviewed_cart_is_out_of_date()
    {
        var cart = await CreateCartAsync();
        var rice = await FindAsync(cart, "Рис");
        var reviewed = (await _shop.AddAsync(User, cart, new[] { new CartAddition(rice.Product, 1, false) })).Cart;
        await _shop.AddAsync(User, reviewed, new[] { new CartAddition(rice.Product, 2, true) });

        // The same press again, as after a lost confirmation or a change made in Silpo.
        var changed = await Assert.ThrowsAsync<SilpoCartChangedException>(() => _shop.AddAsync(User, reviewed, new[] { new CartAddition(rice.Product, 2, true) }));

        Assert.Equal(3, changed.Cart.Lines.Single().Quantity);
        Assert.Equal(3, (await _shop.GetCartAsync(User))!.Lines.Single().Quantity);
    }

    [Fact]
    public async Task A_write_that_silpo_ignored_is_reported()
    {
        var cart = await CreateCartAsync();
        var rice = await FindAsync(cart, "Рис");
        _mcp.IgnoreWrites = true;
        var result = await _shop.AddAsync(User, cart, new[] { new CartAddition(rice.Product, 1, false) });
        Assert.Equal(0, result.Added);
        Assert.Equal(rice.Product.Name, Assert.Single(result.Failed));
    }

    [Fact]
    public async Task Changing_the_time_keeps_address_and_lines()
    {
        var cart = await CreateCartAsync();
        var rice = await FindAsync(cart, "Рис");
        await _shop.AddAsync(User, cart, new[] { new CartAddition(rice.Product, 1, false) });
        var other = (await _shop.GetSlotsAsync(User, cart.BranchId, cart.DeliveryType)).Last();
        var changed = await _shop.SetSlotAsync(User, cart, other);
        Assert.Equal(other, changed.Slot);
        Assert.Equal(cart.AddressText, changed.AddressText);
        Assert.Single(changed.Lines);
    }

    [Fact]
    public async Task A_missing_ingredient_gets_a_labelled_substitute()
    {
        var cart = await CreateCartAsync();
        var choices = await _shop.FindProductsAsync(User, cart, IngredientNeeds.Build(new[] { new Ingredient("Фета", 250, "г"), new Ingredient("Рис", 300, "г") }));
        Assert.Equal("Бринза", choices[0][0].SubstituteName);
        Assert.Equal(2, choices[0][0].Quantity);
        Assert.Null(choices[1][0].SubstituteName);
    }

    [Fact]
    public async Task Only_open_slots_are_offered() =>
        Assert.Equal(3, (await _shop.GetSlotsAsync(User, "stub-branch", "DeliveryHome")).Count);

    [Fact]
    public async Task Carts_of_different_users_are_separate()
    {
        await CreateCartAsync();
        Assert.Null(await _shop.GetCartAsync("another"));
    }

    [Fact]
    public async Task The_cart_is_never_cleared_or_trimmed()
    {
        var cart = await CreateCartAsync();
        var rice = await FindAsync(cart, "Рис");
        await _shop.AddAsync(User, cart, new[] { new CartAddition(rice.Product, 1, false) });
        Assert.DoesNotContain(_mcp.Tools, tool => tool.Contains("clear") || tool.Contains("remove"));
    }

    private sealed class RecordingMcp : ISilpoMcp
    {
        private readonly StubSilpoMcp _stub = new();
        public List<string> Tools { get; } = new();
        public bool IgnoreWrites { get; set; }

        public Task<JsonElement> CallAsync(string userId, string tool, object arguments, CancellationToken cancellationToken = default)
        {
            Tools.Add(tool);
            return IgnoreWrites && tool.EndsWith("_cart_products")
                ? Task.FromResult(JsonSerializer.SerializeToElement(new { success = true }))
                : _stub.CallAsync(userId, tool, arguments, cancellationToken);
        }
    }
}
