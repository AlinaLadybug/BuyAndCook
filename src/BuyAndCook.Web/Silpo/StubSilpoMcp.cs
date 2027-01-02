using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace BuyAndCook.Web.Silpo;

/// <summary>In-memory Silpo with invented products, for tests. Shapes follow the server's published tool schemas.</summary>
public sealed class StubSilpoMcp : ISilpoMcp
{
    private const string Branch = "stub-branch";
    private const string Company = "stub-company";

    private static readonly (string Name, decimal Price, bool Weighted, decimal Step, string Pack)[] Products =
    {
        ("Квасоля біла тестова", 60, false, 1, "400г"),
        ("Квасоля стручкова тестова", 20, false, 1, "400г"),
        ("Свинячий биток тестовий", 250, true, 0.5m, "100г"),
        ("Підчеревина свиняча тестова", 200, true, 0.5m, "100г"),
        ("Цибуля ріпчаста жовта", 30, true, 0.2m, "100г"),
        ("Морква мита", 40, true, 0.2m, "100г"),
        ("Буряк", 20, true, 0.3m, "100г"),
        ("Капуста білоголова", 25, true, 2, "100г"),
        ("Капуста пекінська", 10, true, 0.6m, "100г"),
        ("Картопля", 22, true, 0.5m, "100г"),
        ("Часник", 160, true, 0.1m, "100г"),
        ("Часник гранульований", 5, false, 1, "25г"),
        ("Лавровий лист тестовий", 12, false, 1, "10г"),
        ("Паста томатна тестова", 25, false, 1, "70г"),
        ("Бринза тестова", 60, false, 1, "180г"),
        ("Рис тестовий", 55, false, 1, "1кг"),
        ("Родзинки тестові", 45, false, 1, "100г"),
        ("Олія соняшникова тестова", 80, false, 1, "850мл"),
        ("Сіль кухонна тестова", 20, false, 1, "1кг"),
        ("Перець чорний мелений тестовий", 25, false, 1, "20г"),
        ("Вода питна негазована тестова", 30, false, 1, "6л")
    };

    private readonly ConcurrentDictionary<string, JsonObject> _carts = new();
    private readonly ConcurrentDictionary<string, bool> _slow = new(); // accounts whose answers take a while
    // Accounts that asked about Kyiv see the Kyiv store only, so the pickup tests keep their single store.
    private readonly ConcurrentDictionary<string, bool> _kyivOnly = new();
    private readonly ConcurrentDictionary<(string User, string Tool), bool> _failOnce = new();

    private readonly ConcurrentDictionary<string, Exception> _nextTimes = new(); // after the failed load of the times

    public async Task<JsonElement> CallAsync(string userId, string tool, object arguments, CancellationToken cancellationToken = default)
    {
        // Like the real server, never answer in the same turn: the page renders its progress meanwhile.
        await Task.Yield();
        if (_slow.ContainsKey(userId))
        {
            await Task.Delay(400, cancellationToken);
        }

        var input = JsonSerializer.SerializeToNode(arguments, JsonSerializerOptions.Web)!.AsObject();
        // These addresses alone are slow to answer: a later request or the store list overtakes them.
        if (input["address"] is JsonValue asked && (asked.ToString().Contains("дуже довго") || asked.ToString().Contains("Вигадана")))
        {
            await Task.Delay(1500, cancellationToken);
        }

        lock (_carts)
        {
            return JsonSerializer.SerializeToElement(Respond(userId, tool, input));
        }
    }

    private JsonNode Respond(string userId, string tool, JsonObject input)
    {
        if (_failOnce.TryRemove((userId, tool), out _))
        {
            throw new HttpRequestException("Stub failure.");
        }

        _carts.TryGetValue(userId, out var cart);
        switch (tool)
        {
            case "silpo_get_my_shopping_cart":
                return new JsonObject { ["success"] = true, ["exists"] = cart != null, ["shoppingCartId"] = cart == null ? null : "stub-cart" };
            case "silpo_get_shopping_cart_by_id":
                return new JsonObject { ["success"] = true, ["cart"] = cart!.DeepClone() };
            case "silpo_get_my_delivery_addresses":
                return new JsonObject { ["success"] = true, ["addresses"] = new JsonArray() };
            case "silpo_find_address":
                // A test asks for slow answers with this word in the address.
                if (input["address"]!.GetValue<string>().Contains("повільно"))
                {
                    _slow[userId] = true;
                }

                var typed = input["address"]!.GetValue<string>();
                // A test asks for one failure of a later call with these words.
                if (typed.Contains("збій кошика"))
                {
                    _failOnce[(userId, "silpo_get_my_shopping_cart")] = true;
                }

                if (typed.Contains("збій адрес"))
                {
                    _failOnce[(userId, "silpo_get_my_delivery_addresses")] = true;
                }

                if (typed.Contains("збій часу"))
                {
                    _failOnce[(userId, "silpo_get_time_slots")] = true;
                    // The press of the retry button fails too, or finds the sign-in expired.
                    if (typed.Contains("двічі"))
                    {
                        _nextTimes[userId] = new HttpRequestException("Stub failure.");
                    }

                    if (typed.Contains("без входу"))
                    {
                        _nextTimes[userId] = new SilpoSignInRequiredException();
                    }
                }

                if (typed.Contains("збій способів"))
                {
                    _failOnce[(userId, "silpo_get_available_delivery_types")] = true;
                }

                if (typed.Contains("збій магазинів"))
                {
                    _failOnce[(userId, "silpo_list_branches")] = true;
                }

                if (typed.Contains("збій пошуку"))
                {
                    _failOnce[(userId, "silpo_find_products_batch")] = true;
                }

                if (typed.Contains("Київ"))
                {
                    _kyivOnly[userId] = true;
                }

                // An invented village: a street without a house, or the house whose number was typed.
                if (IngredientNeeds.Normalize(typed).Contains("нава"))
                {
                    var number = new string(typed.Where(char.IsDigit).ToArray());
                    return new JsonObject
                    {
                        ["success"] = true,
                        ["addresses"] = new JsonArray(new JsonObject
                        {
                            ["city"] = "Наварія", ["street"] = "вулиця Зразкова", ["houseNumber"] = number, ["latitude"] = 49.74, ["longitude"] = 23.95,
                            ["houseNumberMatched"] = number != ""
                        })
                    };
                }

                return new JsonObject
                {
                    ["success"] = true,
                    ["addresses"] = new JsonArray(new JsonObject
                    {
                        ["city"] = "Київ", ["street"] = "вулиця Тестова", ["houseNumber"] = "1", ["latitude"] = 50.45, ["longitude"] = 30.52,
                        ["houseNumberMatched"] = input["address"]!.GetValue<string>().Any(char.IsDigit)
                    })
                };
            case "silpo_get_available_delivery_types":
                return new JsonObject
                {
                    ["success"] = true,
                    ["options"] = new JsonArray(
                        new JsonObject { ["deliveryType"] = "DeliveryHome", ["branchId"] = Branch },
                        new JsonObject { ["deliveryType"] = "SelfPickup", ["branchId"] = null })
                };
            case "silpo_list_branches":
                var branches = new JsonArray(new JsonObject
                {
                    ["branchId"] = Branch, ["companyId"] = Company, ["city"] = "Київ", ["address"] = "вулиця Магазинна, 2",
                    ["latitude"] = "50.46", ["longitude"] = "30.53", ["open"] = true
                });
                if (!_kyivOnly.ContainsKey(userId))
                {
                    branches.Add((JsonNode)new JsonObject
                    {
                        ["branchId"] = "stub-branch-navariia", ["companyId"] = Company, ["city"] = "Наварія", ["address"] = "вулиця Вигадана, 3",
                        ["latitude"] = "49.74", ["longitude"] = "23.95", ["open"] = true
                    });
                }

                return new JsonObject { ["success"] = true, ["branches"] = branches };
            case "silpo_get_time_slots":
                if (_nextTimes.TryRemove(userId, out var next))
                {
                    throw next;
                }

                var start = DateTime.UtcNow.Date.AddDays(1).AddHours(9);
                return new JsonObject
                {
                    ["success"] = true,
                    ["slots"] = new JsonArray(Enumerable.Range(0, 4).Select(index => (JsonNode)new JsonObject
                    {
                        ["start"] = start.AddHours(index).ToString("s") + "Z",
                        ["end"] = start.AddHours(index + 1).ToString("s") + "Z",
                        ["available"] = index != 0
                    }).ToArray())
                };
            case "silpo_create_shopping_cart":
                _carts[userId] = NewCart(input);
                return new JsonObject { ["success"] = true, ["shoppingCartId"] = "stub-cart" };
            case "silpo_update_shopping_cart":
                cart!["deliveryType"] = input["deliveryType"]!.DeepClone();
                cart["timeslot"] = input["timeslot"]!.DeepClone();
                cart["address"] = input["address"]!.DeepClone();
                cart["shipments"]![0]!["branchId"] = input["shipments"]![0]!["branchId"]!.DeepClone();
                return new JsonObject { ["success"] = true };
            case "silpo_find_products_batch":
                return new JsonObject
                {
                    ["success"] = true,
                    ["queries"] = new JsonArray(input["products"]!.AsArray().Select(query => Search(query!.GetValue<string>())).ToArray())
                };
            case "silpo_add_cart_products":
                foreach (var item in input["products"]!.AsArray())
                {
                    Lines(cart!).Add(new JsonObject
                    {
                        ["id"] = Guid.NewGuid().ToString(),
                        ["productId"] = item!["productId"]!.DeepClone(),
                        ["name"] = Products[int.Parse(item["productId"]!.GetValue<string>())].Name,
                        ["quantity"] = item["quantity"]!.DeepClone()
                    });
                }

                return new JsonObject { ["success"] = true };
            case "silpo_update_cart_products":
                foreach (var item in input["products"]!.AsArray())
                {
                    Lines(cart!).Single(line => line!["id"]!.GetValue<string>() == item!["id"]!.GetValue<string>())!["quantity"] = item!["quantity"]!.DeepClone();
                }

                return new JsonObject { ["success"] = true };
            default:
                throw new SilpoToolException("Unknown stub tool " + tool);
        }
    }

    private static JsonArray Lines(JsonObject cart) => cart["shipments"]![0]!["products"]!.AsArray();

    private static JsonObject NewCart(JsonObject input) => new()
    {
        ["deliveryType"] = input["deliveryType"]!.DeepClone(),
        ["timeslot"] = input["timeslot"]!.DeepClone(),
        ["address"] = new JsonObject
        {
            ["addressType"] = input["addressType"]!.DeepClone(),
            ["city"] = input["city"]?.DeepClone(),
            ["street"] = input["street"]?.DeepClone(),
            ["house"] = input["house"]?.DeepClone()
        },
        ["shipments"] = new JsonArray(new JsonObject { ["branchId"] = input["branchId"]!.DeepClone(), ["companyId"] = Company, ["products"] = new JsonArray() }),
        ["calculation"] = new JsonObject
        {
            ["totalAfterDiscounts"] = 473.01,
            ["validations"] = new JsonArray(new JsonObject
            {
                ["level"] = "error", ["type"] = "order", ["message"] = "order.cost.min", ["context"] = new JsonObject { ["orderCostMin"] = 799 }
            })
        },
        ["checkoutWebLink"] = "https://silpo.ua/checkout",
        ["checkoutMobileLink"] = "silpo://checkout"
    };

    private static JsonNode Search(string query)
    {
        var words = IngredientNeeds.SplitWords(query).Where(word => word.Length > 2).Select(word => word[..Math.Min(4, word.Length)]).ToList();
        return new JsonObject
        {
            ["query"] = query,
            ["products"] = new JsonArray(Products
                .Select((product, index) => (product, index))
                .Where(item => IngredientNeeds.SplitWords(item.product.Name).Any(word => words.Any(word.StartsWith)))
                .Select(item => (JsonNode)new JsonObject
                {
                    ["id"] = item.index.ToString(), ["name"] = item.product.Name, ["price"] = item.product.Price, ["stock"] = 50, ["available"] = true,
                    ["weighted"] = item.product.Weighted, ["step"] = item.product.Step, ["displayRatio"] = item.product.Pack,
                    ["companyId"] = Company, ["branchId"] = Branch
                }).ToArray())
        };
    }
}
