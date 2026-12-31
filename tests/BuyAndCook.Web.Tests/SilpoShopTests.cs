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
    public async Task Nothing_is_created_when_a_cart_has_appeared()
    {
        var cart = await CreateCartAsync();
        _mcp.Tools.Clear();

        // The page still believes there is no cart.
        var changed = await Assert.ThrowsAsync<SilpoCartChangedException>(() => CreateCartAsync());

        Assert.Equal(cart.Id, changed.Cart.Id);
        Assert.DoesNotContain(_mcp.Tools, tool => tool is "silpo_create_shopping_cart" or "silpo_update_shopping_cart");
    }

    [Fact]
    public async Task Two_tabs_creating_at_once_make_one_cart()
    {
        var release = new TaskCompletionSource();
        _mcp.BeforeCreate = release.Task;

        var first = CreateCartAsync();
        var second = CreateCartAsync();
        // The first create is still under way; the second tab has had time to look for a cart.
        await Task.Delay(200);
        release.SetResult();

        // Either of the two may be the first at the lock.
        await ((Task)Task.WhenAll(first, second)).ContinueWith(_ => { });
        var winner = first.IsFaulted ? second : first;
        var cart = await winner;
        var changed = await Assert.ThrowsAsync<SilpoCartChangedException>(() => winner == first ? second : first);
        Assert.Equal(cart.Id, changed.Cart.Id);
        Assert.Single(_mcp.Tools, tool => tool == "silpo_create_shopping_cart");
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

    [Theory]
    [InlineData("SelfPickup", "stub-branch")]
    [InlineData("DeliveryHome", "other-branch")]
    public async Task A_time_for_a_store_the_cart_has_left_is_not_written(string deliveryType, string branchId)
    {
        var cart = await CreateCartAsync();
        var slot = (await _shop.GetSlotsAsync(User, cart.BranchId, cart.DeliveryType)).Last();
        _mcp.Tools.Clear();

        // What the person was looking at before the cart moved.
        var seen = cart with { DeliveryType = deliveryType, BranchId = branchId };
        var changed = await Assert.ThrowsAsync<SilpoCartChangedException>(() => _shop.SetSlotAsync(User, seen, slot));

        Assert.Equal(cart.BranchId, changed.Cart.BranchId);
        Assert.DoesNotContain("silpo_update_shopping_cart", _mcp.Tools);
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("""{"slots":null}""")]
    [InlineData("""{"slots":"none"}""")]
    public async Task A_reply_without_a_list_of_times_is_a_failure(string reply)
    {
        var shop = new SilpoShop(new Answering(JsonSerializer.Deserialize<JsonElement>(reply)));

        await Assert.ThrowsAsync<SilpoToolException>(() => shop.GetSlotsAsync(User, "branch", "DeliveryHome"));
    }

    [Fact]
    public async Task A_bare_list_of_times_is_read_too()
    {
        var reply = """[{"start":"2099-01-01T10:00:00Z","end":"2099-01-01T12:00:00Z","available":true}]""";
        var shop = new SilpoShop(new Answering(JsonSerializer.Deserialize<JsonElement>(reply)));

        Assert.Single(await shop.GetSlotsAsync(User, "branch", "DeliveryHome"));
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
    public async Task Suggestions_keep_a_street_and_show_only_a_typed_house()
    {
        var shop = new SilpoShop(new Answering(new
        {
            addresses = new object[]
            {
                new { city = "Місто", street = "вулиця Перша", houseNumber = "7", houseNumberMatched = false, latitude = 50, longitude = 30 },
                new { city = "Місто", street = "вулиця Перша", latitude = 50, longitude = 30 },
                new { city = "Місто", street = "вулиця Друга", houseNumber = "5", houseNumberMatched = true, latitude = 50, longitude = 30 },
                new { city = "", street = "", houseNumber = "1", latitude = 50, longitude = 30 },
                new { city = "Без координат", street = "вулиця Третя" },
                new { city = "А", latitude = 50, longitude = 30 },
                new { city = "Б", latitude = 50, longitude = 30 },
                new { city = "В", latitude = 50, longitude = 30 },
                new { city = "Г", latitude = 50, longitude = 30 }
            }
        }));

        var found = await shop.SuggestAddressesAsync(User, "Міс", CancellationToken.None);

        Assert.Equal(new[] { "Місто, вулиця Перша", "Місто, вулиця Друга, 5", "А", "Б", "В" }, found.Select(address => address.Text));
        Assert.Equal(new[] { "", "5", "", "", "" }, found.Select(address => address.House));
    }

    [Theory]
    [InlineData("Міс", "")]
    [InlineData("Міс 7", "7")]
    [InlineData("вулиця 8 Березня", "")]
    public async Task Without_the_match_flag_a_house_needs_a_typed_number(string text, string house)
    {
        var shop = new SilpoShop(new Answering(new
        {
            addresses = new[] { new { city = "Місто", street = "вулиця Перша", houseNumber = "7", latitude = 50, longitude = 30 } }
        }));

        Assert.Equal(house, (await shop.SuggestAddressesAsync(User, text, CancellationToken.None)).Single().House);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task The_cart_moves_to_the_chosen_store(bool hasCart)
    {
        // Before the Kyiv address: after it the stub lists the Kyiv store only.
        var store = (await _shop.GetBranchesAsync(User, CancellationToken.None)).Single(branch => branch.City == "Наварія");
        var cart = hasCart ? await CreateCartAsync() : null;
        var address = new SilpoAddress(store.Address, store.City, store.Address, "", null, false, store.Latitude, store.Longitude);
        var slot = (await _shop.GetSlotsAsync(User, store.Id, "SelfPickup")).First();

        cart = await _shop.SetDeliveryAsync(User, cart, address, "SelfPickup", store, store.Id, slot);

        Assert.Equal(store.Id, cart.BranchId);
    }

    [Fact]
    public async Task All_open_stores_are_listed()
    {
        var shop = new SilpoShop(new Answering(new
        {
            branches = new object[]
            {
                new { branchId = "1", city = "Місто", address = "Перша, 1", latitude = "50", longitude = "30" },
                new { branchId = "2", city = "Місто", address = "Друга, 2", latitude = "50", longitude = "30", open = false },
                new { branchId = "3", city = "Село", address = "Третя, 3", latitude = "49", longitude = "24", open = true }
            }
        }));

        Assert.Equal(new[] { "1", "3" }, (await shop.GetBranchesAsync(User, CancellationToken.None)).Select(branch => branch.Id));
        Assert.Equal(2, (await _shop.GetBranchesAsync(User, CancellationToken.None)).Count);
    }

    [Theory]
    [InlineData("Нава", "1")]
    [InlineData("с. Наварія, вул. Вигад", "1")]
    [InlineData("КАМ’ЯН", "2")]
    [InlineData("камʼян центр", "2")]
    [InlineData("Центр", "2,3")]
    [InlineData("нав", "1,3")]
    [InlineData("аварія", "")]
    [InlineData("вул. просп.", "")]
    [InlineData("Нава 9", "")]
    public void Stores_match_by_word_starts_with_the_city_first(string text, string ids)
    {
        var branches = new[]
        {
            Store("3", "Київ", "вулиця Навчальна, Центр"),
            Store("1", "Наварія", "вулиця Вигадана, 3"),
            Store("2", "Кам'янка", "площа Центральна, 1")
        };

        Assert.Equal(ids, string.Join(",", SilpoShop.MatchBranches(branches, text).Select(branch => branch.Id).OrderBy(id => ids.IndexOf(id, StringComparison.Ordinal))));
    }

    [Fact]
    public void At_most_five_stores_are_offered_and_city_matches_lead()
    {
        var branches = Enumerable.Range(0, 6).Select(index => Store("s" + index, "Київ", "вулиця Навчальна"))
            .Append(Store("city", "Наварія", "Головна"));

        var found = SilpoShop.MatchBranches(branches, "нав");

        Assert.Equal(5, found.Count);
        Assert.Equal("city", found[0].Id);
    }

    private static SilpoBranchInfo Store(string id, string city, string address) => new(id, "company", city, address, 50, 30);

    private const string IntentEnd = ";package=ua.silpo.android;S.browser_fallback_url=https%3A%2F%2Fsilpo.ua%2Fcheckout;end";

    [Fact]
    public async Task The_cart_carries_the_mobile_link()
    {
        Assert.Equal("silpo://checkout", (await CreateCartAsync()).MobileUrl);
    }

    [Theory]
    [InlineData("silpo://checkout", "intent://checkout#Intent;scheme=silpo")]
    [InlineData("https://silpo.ua/app/cart?id=1&x=%20a#/step", "intent://silpo.ua/app/cart?id=1&x=%20a#/step#Intent;scheme=https")]
    [InlineData("silpo:cart", "intent:cart#Intent;scheme=silpo")]
    [InlineData("", "intent://silpo.ua/checkout#Intent;scheme=https")]
    [InlineData(null, "intent://silpo.ua/checkout#Intent;scheme=https")]
    [InlineData("/checkout", "intent://silpo.ua/checkout#Intent;scheme=https")]
    [InlineData("checkout", "intent://silpo.ua/checkout#Intent;scheme=https")]
    [InlineData("javascript:alert(1)", "intent://silpo.ua/checkout#Intent;scheme=https")]
    [InlineData("INTENT://checkout", "intent://silpo.ua/checkout#Intent;scheme=https")]
    [InlineData("data:text/html,x", "intent://silpo.ua/checkout#Intent;scheme=https")]
    [InlineData("content://x/y", "intent://silpo.ua/checkout#Intent;scheme=https")]
    [InlineData("silpo://check out", "intent://silpo.ua/checkout#Intent;scheme=https")]
    [InlineData("silpo://checkout\n", "intent://silpo.ua/checkout#Intent;scheme=https")]
    [InlineData("silpo://checkout#Intent;package=other;end", "intent://silpo.ua/checkout#Intent;scheme=https")]
    public void The_Android_intent_opens_the_app_or_the_checked_web_link(string? mobileLink, string start)
    {
        Assert.Equal(start + IntentEnd, SilpoShop.AndroidIntentUrl(mobileLink, "https://silpo.ua/checkout"));
    }

    [Fact]
    public void Without_any_link_the_Android_intent_opens_the_basket()
    {
        Assert.Equal(
            "intent://silpo.ua/basket#Intent;scheme=https;package=ua.silpo.android;S.browser_fallback_url=https%3A%2F%2Fsilpo.ua%2Fbasket;end",
            SilpoShop.AndroidIntentUrl(null, null));
    }

    private sealed class Answering(object answer) : ISilpoMcp
    {
        public Task<JsonElement> CallAsync(string userId, string tool, object arguments, CancellationToken cancellationToken = default) =>
            Task.FromResult(JsonSerializer.SerializeToElement(answer));
    }

    [Theory]
    [InlineData("null")]
    [InlineData("\"Service unavailable\"")]
    [InlineData("[]")]
    [InlineData("{\"success\":true,\"exists\":true}")]
    [InlineData("{\"success\":true,\"exists\":true,\"shoppingCartId\":null}")]
    public async Task An_unreadable_cart_answer_is_not_no_cart(string answer)
    {
        var shop = new SilpoShop(new Answering(JsonSerializer.Deserialize<JsonElement>(answer)));
        await Assert.ThrowsAsync<SilpoToolException>(() => shop.GetCartAsync(User));
    }

    [Theory]
    [InlineData("{\"success\":true}")]
    [InlineData("{\"success\":true,\"exists\":false}")]
    public async Task An_answer_without_a_cart_means_there_is_none(string answer)
    {
        var shop = new SilpoShop(new Answering(JsonSerializer.Deserialize<JsonElement>(answer)));
        Assert.Null(await shop.GetCartAsync(User));
    }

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
        public Task BeforeCreate { get; set; } = Task.CompletedTask;

        public async Task<JsonElement> CallAsync(string userId, string tool, object arguments, CancellationToken cancellationToken = default)
        {
            Tools.Add(tool);
            if (tool == "silpo_create_shopping_cart")
            {
                await BeforeCreate;
            }

            return await ( IgnoreWrites && tool.EndsWith("_cart_products")
                ? Task.FromResult(JsonSerializer.SerializeToElement(new { success = true }))
                : _stub.CallAsync(userId, tool, arguments, cancellationToken));
        }
    }
}
