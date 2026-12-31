using System.Collections.Concurrent;
using System.Globalization;
using System.Text.Json;

namespace BuyAndCook.Web.Silpo;

public sealed record SilpoSlot(string Start, string End)
{
    public DateTimeOffset StartsAt => ParseUtc(Start);
    public DateTimeOffset EndsAt => ParseUtc(End);

    // Silpo sends UTC, sometimes without the offset.
    private static DateTimeOffset ParseUtc(string value) =>
        DateTimeOffset.Parse(value, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal);
}

public sealed record SilpoCartLine(string LineId, string ProductId, string Name, decimal Quantity);

public sealed record SilpoCart(
    string Id,
    string DeliveryType,
    string BranchId,
    string CompanyId,
    string AddressText,
    SilpoSlot? Slot,
    IReadOnlyList<SilpoCartLine> Lines,
    decimal? Total,
    IReadOnlyList<string> Problems,
    string? CheckoutUrl,
    decimal? MinimumOrder = null,
    string? MobileUrl = null)
{
    public bool IsReady => BranchId != "" && Slot != null && Slot.EndsAt > DateTimeOffset.UtcNow.AddMinutes(5) && !Problems.Contains("timeslot");
}

public sealed record SilpoAddress(string Text, string? City, string? Street, string? House, string? District, bool IsFlat, double Latitude, double Longitude);

public sealed record SilpoDeliveryOption(string Type, string? BranchId);

public sealed record SilpoBranchInfo(string Id, string CompanyId, string City, string Address, double Latitude, double Longitude);

public sealed record CartAddition(SilpoProduct Product, decimal Quantity, bool IncreaseExisting);

/// <summary>Failed: products that are not in the cart with the expected quantity after the write.</summary>
public sealed record CartAdditionResult(SilpoCart Cart, int Added, IReadOnlyList<string> AlreadyInCart, IReadOnlyList<string> Failed);

/// <summary>The cart is no longer the one the guest reviewed, so nothing was written.</summary>
public sealed class SilpoCartChangedException(SilpoCart cart) : Exception
{
    public SilpoCart Cart => cart;
}

/// <summary>The recipe-to-cart steps on top of the Silpo tools. Never removes or replaces what the guest already has.</summary>
public sealed class SilpoShop(ISilpoMcp mcp)
{
    // Silpo's own company, used for home delivery; pickup stores report theirs.
    private const string DefaultCompanyId = "1ec88c5d-a050-669c-8467-570a157f3e31";
    private const int MaxProductsPerSearch = 30;

    private static readonly string[] SupportedDelivery = { "DeliveryHome", "LongDelivery", "WideAssortDelivery", "SelfPickup" };

    // Words for a kind of place: a guest may type them, a store may spell them another way or not at all.
    private static readonly string[] PlaceTypes = { "с", "м", "смт", "село", "місто", "вул", "вулиця", "просп", "проспект", "пров", "провулок", "пл", "площа", "бульвар", "бул" };

    // Per user, as in SilpoOAuth: two tabs must not both find no cart and create one each.
    private readonly ConcurrentDictionary<string, SemaphoreSlim> _createLocks = new();

    public async Task<SilpoCart?> GetCartAsync(string userId)
    {
        var mine = await mcp.CallAsync(userId, "silpo_get_my_shopping_cart", new { });
        var id = Text(mine, "shoppingCartId");
        var exists = Find(mine, "exists")?.ValueKind;
        // An answer that cannot be read is not "no cart".
        if (mine.ValueKind != JsonValueKind.Object || (exists == JsonValueKind.True && id == ""))
        {
            throw new SilpoToolException("Не вдалося прочитати кошик.");
        }

        if (id == "" || exists == JsonValueKind.False)
        {
            return null;
        }

        return ParseCart(id, await GetRawCartAsync(userId, id));
    }

    public async Task<IReadOnlyList<SilpoAddress>> GetSavedAddressesAsync(string userId)
    {
        var response = await mcp.CallAsync(userId, "silpo_get_my_delivery_addresses", new { });
        return Items(response, "addresses")
            .Where(item => Number(item, "latitude") != null && Number(item, "longitude") != null)
            .Select(item => ToAddress(item, Text(item, "building"), Text(item, "apartment")))
            .ToList();
    }

    public async Task<IReadOnlyList<SilpoAddress>> FindAddressAsync(string userId, string text)
    {
        var response = await mcp.CallAsync(userId, "silpo_find_address", new { address = text.Trim() });
        return Items(response, "addresses")
            .Where(item => Number(item, "latitude") != null && Number(item, "longitude") != null
                && Text(item, "houseNumber") != ""
                && Find(item, "houseNumberMatched") is not { ValueKind: JsonValueKind.False })
            .Select(item => ToAddress(item, Text(item, "houseNumber"), ""))
            .Take(5)
            .ToList();
    }

    /// <summary>For typing: keeps a city or a street too. House is "" unless Silpo matched the typed number.</summary>
    public async Task<IReadOnlyList<SilpoAddress>> SuggestAddressesAsync(string userId, string text, CancellationToken cancellationToken)
    {
        var response = await mcp.CallAsync(userId, "silpo_find_address", new { address = text.Trim() }, cancellationToken);
        return Items(response, "addresses")
            .Where(item => Number(item, "latitude") != null && Number(item, "longitude") != null
                && (Text(item, "city") != "" || Text(item, "street") != ""))
            .Select(item => ToAddress(item, // Without the flag a house number counts only when it was typed.
                (Find(item, "houseNumberMatched") is { } matched ? matched.ValueKind != JsonValueKind.False : text.Contains(Text(item, "houseNumber"), StringComparison.OrdinalIgnoreCase)) ? Text(item, "houseNumber") : "", ""))
            .DistinctBy(address => address.Text)
            .Take(5)
            .ToList();
    }

    public async Task<IReadOnlyList<SilpoDeliveryOption>> GetDeliveryOptionsAsync(string userId, SilpoAddress address)
    {
        var response = await mcp.CallAsync(userId, "silpo_get_available_delivery_types", new { address.Latitude, address.Longitude });
        return Items(response, "options")
            .Select(item => new SilpoDeliveryOption(Text(item, "deliveryType"), Text(item, "branchId") is { Length: > 0 } id ? id : null))
            .Where(option => SupportedDelivery.Contains(option.Type) && (option.BranchId != null || option.Type == "SelfPickup"))
            .DistinctBy(option => option.Type)
            .OrderBy(option => Array.IndexOf(SupportedDelivery, option.Type))
            .ToList();
    }

    public async Task<IReadOnlyList<SilpoBranchInfo>> GetPickupBranchesAsync(string userId, SilpoAddress near) =>
        (await GetBranchesAsync(userId, CancellationToken.None))
            .OrderBy(branch => Distance(near, branch))
            .Take(5)
            .ToList();

    /// <summary>All open stores with pickup.</summary>
    public async Task<IReadOnlyList<SilpoBranchInfo>> GetBranchesAsync(string userId, CancellationToken cancellationToken)
    {
        var response = await mcp.CallAsync(userId, "silpo_list_branches", new { hasPickup = true, limit = 500 }, cancellationToken);
        return Items(response, "branches")
            .Where(item => Find(item, "open") is not { ValueKind: JsonValueKind.False }
                && Number(item, "latitude") != null && Number(item, "longitude") != null)
            .Select(item => new SilpoBranchInfo(
                Text(item, "branchId"),
                Text(item, "companyId") is { Length: > 0 } company ? company : DefaultCompanyId,
                Text(item, "city"),
                Text(item, "address"),
                (double)Number(item, "latitude")!,
                (double)Number(item, "longitude")!))
            .ToList();
    }

    /// <summary>Stores where every typed word starts a word of the city or the address; matches by city go first.</summary>
    public static IReadOnlyList<SilpoBranchInfo> MatchBranches(IEnumerable<SilpoBranchInfo> branches, string text)
    {
        var typed = IngredientNeeds.SplitWords(text).Except(PlaceTypes).ToList();
        if (typed.Count == 0)
        {
            return Array.Empty<SilpoBranchInfo>();
        }

        static bool Starts(IReadOnlyList<string> words, string start) => words.Any(word => word.StartsWith(start, StringComparison.Ordinal));

        return branches
            .Select(branch => (branch, City: IngredientNeeds.SplitWords(branch.City), All: IngredientNeeds.SplitWords($"{branch.City}, {branch.Address}")))
            .Where(item => typed.All(word => Starts(item.All, word)))
            .OrderByDescending(item => typed.Any(word => Starts(item.City, word)))
            .Select(item => item.branch)
            .Take(5)
            .ToList();
    }

    public async Task<IReadOnlyList<SilpoSlot>> GetSlotsAsync(string userId, string branchId, string deliveryType)
    {
        var response = await mcp.CallAsync(userId, "silpo_get_time_slots", new { branchId, deliveryTypes = new[] { deliveryType }, limit = 100 });
        // An answer that cannot be read is not "no free time".
        if ((response.ValueKind == JsonValueKind.Array ? response : Find(response, "slots")) is not { ValueKind: JsonValueKind.Array } slots)
        {
            throw new SilpoToolException("Не вдалося прочитати вільний час.");
        }

        return slots.EnumerateArray()
            .Where(item => Find(item, "available") is { ValueKind: JsonValueKind.True })
            .Select(item => new SilpoSlot(Text(item, "start"), Text(item, "end")))
            .Where(slot => slot.EndsAt > DateTimeOffset.UtcNow.AddMinutes(5))
            .OrderBy(slot => slot.StartsAt)
            .ToList();
    }

    /// <summary>Creates the cart, or moves the existing one to this address, store and time.</summary>
    public async Task<SilpoCart> SetDeliveryAsync(string userId, SilpoCart? cart, SilpoAddress address, string deliveryType, SilpoBranchInfo? pickup, string branchId, SilpoSlot slot)
    {
        var addressType = pickup != null ? "self-pickup" : address.IsFlat ? "flat" : "house";
        var latitude = pickup?.Latitude ?? address.Latitude;
        var longitude = pickup?.Longitude ?? address.Longitude;
        var city = pickup?.City ?? address.City;
        var street = pickup?.Address ?? address.Street;
        var house = pickup != null ? null : address.House;
        var district = pickup != null ? null : address.District;
        var timeslot = new { start = slot.Start, end = slot.End };

        if (cart == null)
        {
            var gate = _createLocks.GetOrAdd(userId, _ => new SemaphoreSlim(1, 1));
            await gate.WaitAsync();
            try
            {
                // There may be one by now: another tab, an earlier create whose answer was lost, or one made in the Silpo app.
                if (await GetCartAsync(userId) is { } existing)
                {
                    throw new SilpoCartChangedException(existing);
                }

                var arguments = WithoutNulls(new { addressType, latitude, longitude, city, street, house, district, deliveryType, timeslot, branchId });
                await mcp.CallAsync(userId, "silpo_create_shopping_cart", arguments);
            }
            finally
            {
                gate.Release();
            }
        }
        else
        {
            var cartAddress = WithoutNulls(new
            {
                addressType,
                latitude = latitude.ToString(CultureInfo.InvariantCulture),
                longitude = longitude.ToString(CultureInfo.InvariantCulture),
                city,
                street,
                house,
                district
            });
            await mcp.CallAsync(userId, "silpo_update_shopping_cart", new
            {
                shoppingCartId = cart.Id,
                deliveryType,
                timeslot,
                address = cartAddress,
                shipments = new[] { new { companyId = pickup?.CompanyId ?? DefaultCompanyId, branchId } }
            });
        }

        return await GetCartAsync(userId) ?? throw new SilpoToolException("Сільпо не створило кошик. Спробуй ще раз.");
    }

    /// <summary>Changes only the time; address and store are sent back exactly as Silpo returned them.</summary>
    public async Task<SilpoCart> SetSlotAsync(string userId, SilpoCart cart, SilpoSlot slot)
    {
        var raw = await GetRawCartAsync(userId, cart.Id);
        // The time was offered for the store on screen: another tab or the Silpo app may have changed it.
        var now = ParseCart(cart.Id, raw);
        if (now.BranchId != cart.BranchId || now.DeliveryType != cart.DeliveryType)
        {
            throw new SilpoCartChangedException(now);
        }

        await mcp.CallAsync(userId, "silpo_update_shopping_cart", new
        {
            shoppingCartId = cart.Id,
            deliveryType = Text(raw, "deliveryType"),
            timeslot = new { start = slot.Start, end = slot.End },
            address = Find(raw, "address"),
            shipments = Items(raw, "shipments").Select(item => new { companyId = Text(item, "companyId"), branchId = Text(item, "branchId") }).ToArray()
        });
        return ParseCart(cart.Id, await GetRawCartAsync(userId, cart.Id));
    }

    /// <summary>Ranked products per need, in the same order as the needs.</summary>
    public async Task<IReadOnlyList<IReadOnlyList<ProductChoice>>> FindProductsAsync(string userId, SilpoCart cart, IReadOnlyList<IngredientNeed> needs)
    {
        var choices = (await SearchAsync(userId, cart, needs)).ToArray();
        var missing = Enumerable.Range(0, needs.Count).Where(index => choices[index].Count == 0 && needs[index].Rule.Substitute != null).ToList();
        if (missing.Count > 0)
        {
            var substitutes = await SearchAsync(userId, cart, missing.Select(index => needs[index] with { Rule = needs[index].Rule.Substitute! }).ToList());
            foreach (var (index, found) in missing.Zip(substitutes))
            {
                choices[index] = found.Select(choice => choice with { SubstituteName = needs[index].Rule.Substitute!.Key }).ToList();
            }
        }

        return choices;
    }

    private async Task<IReadOnlyList<IReadOnlyList<ProductChoice>>> SearchAsync(string userId, SilpoCart cart, IReadOnlyList<IngredientNeed> needs)
    {
        var found = new Dictionary<string, List<SilpoProduct>>(StringComparer.OrdinalIgnoreCase);
        foreach (var queries in needs.Select(need => need.Rule.Query).Distinct(StringComparer.OrdinalIgnoreCase).Chunk(MaxProductsPerSearch))
        {
            var response = await mcp.CallAsync(userId, "silpo_find_products_batch", new
            {
                branchId = cart.BranchId,
                deliveryType = cart.DeliveryType,
                timeslotStart = cart.Slot!.Start,
                timeslotEnd = cart.Slot.End,
                products = queries,
                limit = 30
            });
            foreach (var query in Items(response, "queries"))
            {
                found[Text(query, "query")] = Items(query, "products").Select(item => ToProduct(item, cart)).ToList();
            }
        }

        return needs
            .Select(need => found.TryGetValue(need.Rule.Query, out var products)
                ? ProductMatcher.Rank(need, products)
                : Array.Empty<ProductChoice>())
            .ToList();
    }

    public async Task<CartAdditionResult> AddAsync(string userId, SilpoCart cart, IReadOnlyList<CartAddition> additions)
    {
        // Read again right before writing: the guest may have changed the cart in the Silpo app meanwhile.
        var before = ParseCart(cart.Id, await GetRawCartAsync(userId, cart.Id));
        // The quantities to add were worked out from the reviewed cart. Applying them to a different one
        // (changed in Silpo, or our own write whose confirmation got lost) would buy too much.
        if (before.BranchId != cart.BranchId || additions.Any(item => item.IncreaseExisting && QuantityOf(before, item) != QuantityOf(cart, item)))
        {
            throw new SilpoCartChangedException(before);
        }

        var expected = new List<(string ProductId, string Name, decimal Quantity)>();
        var alreadyInCart = new List<string>();
        var added = new List<object>();
        var updated = new List<object>();

        foreach (var addition in additions)
        {
            var product = addition.Product;
            var line = before.Lines.FirstOrDefault(item => item.ProductId == product.Id);
            if (line == null)
            {
                added.Add(new { productId = product.Id, companyId = product.CompanyId, branchId = product.BranchId, quantity = addition.Quantity });
                expected.Add((product.Id, product.Name, addition.Quantity));
            }
            else if (addition.IncreaseExisting)
            {
                // An update sends the absolute quantity: with an unreadable current one it would shrink the line.
                if (line.LineId == "" || line.Quantity <= 0)
                {
                    throw new SilpoToolException("Не вдалося прочитати кількість у кошику.");
                }

                updated.Add(new { id = line.LineId, quantity = line.Quantity + addition.Quantity });
                expected.Add((product.Id, product.Name, line.Quantity + addition.Quantity));
            }
            else
            {
                alreadyInCart.Add(product.Name);
            }
        }

        if (added.Count > 0)
        {
            await mcp.CallAsync(userId, "silpo_add_cart_products", new { shoppingCartId = cart.Id, products = added });
        }

        if (updated.Count > 0)
        {
            await mcp.CallAsync(userId, "silpo_update_cart_products", new { shoppingCartId = cart.Id, products = updated });
        }

        var after = ParseCart(cart.Id, await GetRawCartAsync(userId, cart.Id));
        var failed = expected
            .Where(item => after.Lines.FirstOrDefault(line => line.ProductId == item.ProductId)?.Quantity != item.Quantity)
            .Select(item => item.Name)
            .ToList();
        return new CartAdditionResult(after, expected.Count - failed.Count, alreadyInCart, failed);
    }

    private static decimal? QuantityOf(SilpoCart cart, CartAddition item) =>
        cart.Lines.FirstOrDefault(line => line.ProductId == item.Product.Id)?.Quantity;

    private async Task<JsonElement> GetRawCartAsync(string userId, string cartId)
    {
        var response = await mcp.CallAsync(userId, "silpo_get_shopping_cart_by_id", new { shoppingCartId = cartId });
        return Find(response, "cart") ?? response;
    }

    private static SilpoCart ParseCart(string id, JsonElement cart)
    {
        var shipments = Items(cart, "shipments").ToList();
        var calculation = Find(cart, "calculation") ?? default;
        var address = Find(cart, "address") ?? default;
        var slot = Find(cart, "timeslot") ?? default;
        var link = Text(cart, "checkoutWebLink");
        return new SilpoCart(
            id,
            Text(cart, "deliveryType"),
            shipments.Count > 0 ? Text(shipments[0], "branchId") : "",
            shipments.Count > 0 && Text(shipments[0], "companyId") is { Length: > 0 } company ? company : DefaultCompanyId,
            string.Join(", ", new[] { Text(address, "city"), Text(address, "street"), Text(address, "house") }.Where(part => part != "")),
            Text(slot, "start") != "" && Text(slot, "end") != "" ? new SilpoSlot(Text(slot, "start"), Text(slot, "end")) : null,
            shipments.SelectMany(shipment => Items(shipment, "products")).Select(item => new SilpoCartLine(
                Text(item, "id"),
                Text(item, "productId"),
                Text(item, "name") is { Length: > 0 } name ? name : Text(item, "title"),
                Number(item, "quantity") ?? 0)).ToList(),
            Number(calculation, "totalAfterDiscounts"),
            Items(calculation, "validations").Where(item => Text(item, "level") == "error").Select(item => Text(item, "type")).Distinct().ToList(),
            IsSilpoLink(link) ? link : null,
            Items(calculation, "validations").Where(item => Text(item, "message") == "order.cost.min")
                .Select(item => Number(Find(item, "context") ?? default, "orderCostMin")).FirstOrDefault(),
            Text(cart, "checkoutMobileLink"));
    }

    /// <summary>
    /// An Android intent that opens the Silpo app and falls back to the website. The format of the mobile link
    /// is not documented; the pinned package makes any ordinary scheme safe to hand over.
    /// </summary>
    public static string AndroidIntentUrl(string? mobileLink, string? checkoutUrl)
    {
        var web = checkoutUrl ?? "https://silpo.ua/basket";
        var usable = mobileLink != null
            && !mobileLink.Any(c => char.IsWhiteSpace(c) || char.IsControl(c))
            && !mobileLink.Contains("#Intent;")
            && Uri.TryCreate(mobileLink, UriKind.Absolute, out var uri)
            && uri.Scheme is not ("intent" or "javascript" or "data" or "file" or "blob" or "content");
        var link = usable ? mobileLink! : web;
        var colon = link.IndexOf(':');
        return $"intent:{link[(colon + 1)..]}#Intent;scheme={link[..colon].ToLowerInvariant()};package=ua.silpo.android;"
            + $"S.browser_fallback_url={Uri.EscapeDataString(web)};end";
    }

    private static bool IsSilpoLink(string link) =>
        Uri.TryCreate(link, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps
        && (uri.Host == "silpo.ua" || uri.Host.EndsWith(".silpo.ua", StringComparison.OrdinalIgnoreCase));

    private static SilpoProduct ToProduct(JsonElement item, SilpoCart cart) => new(
        Text(item, "id"),
        Text(item, "name"),
        Number(item, "price") ?? 0,
        Number(item, "stock") ?? 0,
        Find(item, "available") is not { ValueKind: JsonValueKind.False },
        Find(item, "weighted") is { ValueKind: JsonValueKind.True },
        Number(item, "step") ?? 0,
        Text(item, "displayRatio"),
        Text(item, "companyId") is { Length: > 0 } company ? company : cart.CompanyId,
        Text(item, "branchId") is { Length: > 0 } branch ? branch : cart.BranchId);

    private static SilpoAddress ToAddress(JsonElement item, string house, string apartment)
    {
        var (city, street) = (Text(item, "city"), Text(item, "street"));
        var text = string.Join(", ", new[] { city, street, house, apartment == "" ? "" : "кв. " + apartment }.Where(part => part != ""));
        return new SilpoAddress(
            text, city, street, house, Text(item, "district"), apartment != "",
            (double)Number(item, "latitude")!, (double)Number(item, "longitude")!);
    }

    private static double Distance(SilpoAddress from, SilpoBranchInfo to)
    {
        var x = (to.Longitude - from.Longitude) * Math.Cos(from.Latitude * Math.PI / 180);
        var y = to.Latitude - from.Latitude;
        return x * x + y * y;
    }

    private static Dictionary<string, object?> WithoutNulls(object value) => value.GetType().GetProperties()
        .Select(property => (property.Name, Value: property.GetValue(value)))
        .Where(item => item.Value is not null and not "")
        .ToDictionary(item => item.Name, item => item.Value);

    private static JsonElement? Find(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) && value.ValueKind != JsonValueKind.Null ? value : null;

    private static string Text(JsonElement element, string name) => Find(element, name) switch
    {
        { ValueKind: JsonValueKind.String } value => value.GetString()!,
        { ValueKind: JsonValueKind.Number } value => value.GetRawText(),
        _ => ""
    };

    private static decimal? Number(JsonElement element, string name) =>
        decimal.TryParse(Text(element, name), NumberStyles.Float, CultureInfo.InvariantCulture, out var value) ? value : null;

    private static IEnumerable<JsonElement> Items(JsonElement element, string name)
    {
        var list = element.ValueKind == JsonValueKind.Array ? element : Find(element, name);
        return list is { ValueKind: JsonValueKind.Array } items ? items.EnumerateArray() : Enumerable.Empty<JsonElement>();
    }
}
