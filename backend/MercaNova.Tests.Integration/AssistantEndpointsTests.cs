using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using MercaNova.Api.Assistant;
using MercaNova.Api.Catalog;
using MercaNova.Api.Cart;
using MercaNova.Api.Checkout;
using MercaNova.Api.Common;
using MercaNova.Api.Configuration;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace MercaNova.Tests.Integration;

public class AssistantEndpointsTests(ImportedDatabaseFixture fixture) : IClassFixture<ImportedDatabaseFixture>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task SendMessage_SearchWithSpecFilter_PersistsGroundedReplyAndPrivateTrace()
    {
        var fake = new ScriptedClient(
            _ => Call("search_products", new Dictionary<string, object?>
            {
                ["query"] = "wireless",
                ["category"] = "Headphones",
                ["specFilters"] = new[] { new { name = "Wireless", value = "Yes" } },
            }),
            messages =>
            {
                var result = (JsonElement)messages.Last().Contents.OfType<FunctionResultContent>().Single().Result!;
                var product = result.GetProperty("products").EnumerateArray().First();
                return Reply("Encontré una opción inalámbrica con stock.", product.GetProperty("productId").GetString()!);
            });
        await using var factory = WithClient(fake);
        using var owner = SessionClient(factory);
        using var stranger = SessionClient(factory);
        var conversation = await CreateAsync(owner);
        var path = $"/api/conversations/{conversation}/messages";

        using var sent = await owner.PostAsJsonAsync(path, new SendMessageRequest("¿Tenés auriculares inalámbricos?", null), Ct);
        var reply = await ShopApi.ReadAsync<AssistantReply>(sent);
        var messages = await owner.GetFromJsonAsync<ChatMessageDto[]>(path, Ct);
        var runPath = $"/api/agent-runs/{reply.RunId}";
        var trace = await owner.GetFromJsonAsync<AgentRunDto>(runPath, Ct);

        Assert.False(reply.Degraded);
        var product = Assert.Single(reply.Products);
        Assert.True(product.Availability.AvailableQty > 0);
        await using var lookup = fixture.CreateDbContext();
        Assert.Equal("Yes", await lookup.Db.ProductSpecs.Where(spec => spec.ProductId == product.ProductId &&
            spec.AttributeName == "Wireless").Select(spec => spec.ValueText).SingleAsync(Ct));
        Assert.NotNull(messages);
        Assert.Equal(new[] { "user", "assistant" }, messages.Select(message => message.Role));
        Assert.Equal(reply.RunId, messages[1].Reply!.RunId);
        Assert.Equal("final_answer", trace!.StopReason);
        var step = Assert.Single(trace.Steps, item => item.ToolName == "search_products");
        Assert.False(step.Args!.Value.TryGetProperty("query", out _));
        Assert.Equal(HttpStatusCode.NotFound, (await stranger.GetAsync(path, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await stranger.GetAsync(runPath, Ct)).StatusCode);
    }

    [Fact]
    public async Task SendMessage_ExplicitAddAfterReadingProduct_UpdatesOnlyTheRequestSessionCart()
    {
        await using var lookup = fixture.CreateDbContext();
        var productId = await lookup.Db.Products.Where(product => product.Inventory.Sum(stock => stock.AvailableQty) > 0)
            .OrderBy(product => product.ProductId).Select(product => product.ProductId).FirstAsync(Ct);
        var fake = new ScriptedClient(
            _ => Call("get_product_details", new Dictionary<string, object?> { ["productId"] = productId }),
            messages =>
            {
                Assert.Contains("edit_cart_item(productId, operation, quantity)", messages.First().Text);
                Assert.Contains(messages.SelectMany(message => message.Contents), content => content is FunctionResultContent);
                return Call("add_to_cart", new Dictionary<string, object?> { ["productId"] = productId, ["quantity"] = 1 });
            },
            messages =>
            {
                var toolResult = messages.SelectMany(message => message.Contents).OfType<FunctionResultContent>().Last();
                var payload = Assert.IsType<JsonElement>(toolResult.Result);
                Assert.Equal(1, payload.GetProperty("itemCount").GetInt32());
                return Reply("Agregué el producto al carrito.", productId);
            });
        await using var factory = WithClient(fake);
        using var owner = SessionClient(factory);
        using var stranger = SessionClient(factory);
        var conversation = await CreateAsync(owner);

        using var sent = await owner.PostAsJsonAsync($"/api/conversations/{conversation}/messages",
            new SendMessageRequest($"Agregá {productId} al carrito", "text"), Ct);
        var reply = await ShopApi.ReadAsync<AssistantReply>(sent);

        Assert.True(reply.CartChanged);
        Assert.Equal(productId, Assert.Single(reply.Cart!.Lines).Product.ProductId);
        var otherCart = await stranger.GetFromJsonAsync<CartDto>("/api/cart", Ct);
        Assert.Empty(otherCart!.Lines);
    }

    [Fact]
    public async Task SendMessage_LongInput_Returns422WithoutUsingTheModel()
    {
        await using var factory = WithClient(new ScriptedClient());
        using var client = SessionClient(factory);
        var conversation = await CreateAsync(client);

        using var response = await client.PostAsJsonAsync($"/api/conversations/{conversation}/messages",
            new SendMessageRequest(new string('a', 1001), null), Ct);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Equal(ErrorCodes.ValidationError, await ShopApi.ReadCodeAsync(response));
    }

    [Fact]
    public async Task SendMessage_CategoryQuestion_ListsTheCatalogAndLetsTheUserBrowse()
    {
        await using var factory = WithClient(new ScriptedClient(), new ScriptedClient());
        using var client = SessionClient(factory);
        var conversation = await CreateAsync(client);
        var categories = await client.GetFromJsonAsync<CategoryDto[]>("/api/categories", Ct);
        Assert.NotEmpty(categories!);

        foreach (var question in new[] { "que categorias hay", "¿Qué tipos de productos venden?" })
        {
            var reply = await SendAsync(question);
            Assert.False(reply.Degraded);
            Assert.Empty(reply.Products);
            Assert.All(categories!, category => Assert.Contains(category.Name, reply.Message));
            Assert.Contains("Teclados (Keyboards)", reply.Message);
            Assert.Equal("¿Cuál querés explorar?", reply.ClarificationQuestion);
        }

        var selected = await SendAsync("teclados");
        Assert.NotEmpty(selected.Products);
        Assert.All(selected.Products, product => Assert.Equal("Keyboards", product.Category));

        async Task<AssistantReply> SendAsync(string text)
        {
            using var sent = await client.PostAsJsonAsync($"/api/conversations/{conversation}/messages",
                new SendMessageRequest(text, "text", LlmProviders.Ollama), Ct);
            return await ShopApi.ReadAsync<AssistantReply>(sent);
        }
    }

    [Fact]
    public async Task SendMessage_HelpAndAmbiguousPurchase_ReturnActionsAndVerifiedVariantsWithoutChangingCart()
    {
        await using var factory = WithClient(new ScriptedClient(), new ScriptedClient());
        using var client = SessionClient(factory);
        var conversation = await CreateAsync(client);

        using var helpResponse = await client.PostAsJsonAsync($"/api/conversations/{conversation}/messages",
            new SendMessageRequest("¿Qué acciones puedo hacer?", "text", LlmProviders.Ollama), Ct);
        var help = await ShopApi.ReadAsync<AssistantReply>(helpResponse);
        Assert.False(help.Degraded);
        Assert.Contains("Comparar", help.Message);
        Assert.Contains("Nuevo chat", help.Message);
        Assert.Empty(help.Products);

        using var purchaseResponse = await client.PostAsJsonAsync($"/api/conversations/{conversation}/messages",
            new SendMessageRequest("quiero comprar atlas air 14", "text", LlmProviders.Ollama), Ct);
        var purchase = await ShopApi.ReadAsync<AssistantReply>(purchaseResponse);
        Assert.False(purchase.Degraded);
        Assert.False(purchase.CartChanged);
        Assert.True(purchase.Products.Count > 1);
        Assert.All(purchase.Products, product => Assert.Contains("Atlas Air 14", product.Name));
        Assert.Contains("Elegí", purchase.Message);
        Assert.Empty((await client.GetFromJsonAsync<CartDto>("/api/cart", Ct))!.Lines);
    }

    [Fact]
    public async Task SendMessage_NamedPurchaseAndContextualAdd_UsesTheRequestedKeyboard()
    {
        await using var factory = WithClient(new ScriptedClient(), new ScriptedClient());
        using var client = SessionClient(factory);
        var conversation = await CreateAsync(client);

        var selection = await SendAsync("quiero hacer una compra del teclado Voltix Keys Pro SplitErgonomic");
        Assert.Equal("Voltix Keys Pro SplitErgonomic", Assert.Single(selection.Products).Name);
        Assert.False(selection.CartChanged);

        var added = await SendAsync("quiero agregar al carrito el voltix");
        Assert.True(added.CartChanged);
        Assert.Equal("checkout", added.NextAction);
        Assert.Equal(selection.Products[0].ProductId, Assert.Single(added.Cart!.Lines).Product.ProductId);
        Assert.Equal(1, added.Cart.ItemCount);

        var checkout = await SendAsync("quiero finalizar la compra");
        Assert.Equal("checkout", checkout.NextAction);
        Assert.Empty((await client.GetFromJsonAsync<OrderSummaryDto[]>("/api/orders", Ct))!);

        async Task<AssistantReply> SendAsync(string text)
        {
            using var sent = await client.PostAsJsonAsync($"/api/conversations/{conversation}/messages",
                new SendMessageRequest(text, "text", LlmProviders.Ollama), Ct);
            return await ShopApi.ReadAsync<AssistantReply>(sent);
        }
    }

    [Fact]
    public async Task SendMessage_AddUsesProductOrdinalAndCanResumeAQuantityAfterClarification()
    {
        await using var factory = WithClient(new ScriptedClient(), new ScriptedClient());
        using var owner = SessionClient(factory);
        var conversation = await CreateAsync(owner);
        var listed = await SendAsync(conversation, "laptops entre 1000 y 1500");
        Assert.NotEmpty(listed.Products);
        var added = await SendAsync(conversation, "quiero agregar 1 unidad del primer producto");
        Assert.True(added.CartChanged);
        Assert.Equal(listed.Products[0].ProductId, Assert.Single(added.Cart!.Lines).Product.ProductId);

        var otherConversation = await CreateAsync(owner);
        var clarification = await SendAsync(otherConversation, "quiero agregar 2 unidades del primer producto");
        Assert.False(clarification.CartChanged);
        Assert.Contains("Qué producto", clarification.ClarificationQuestion);
        var resumed = await SendAsync(otherConversation, "de este producto Aether Studio 16 32/2048");
        Assert.True(resumed.CartChanged);
        var previous = added.Cart.Lines.FirstOrDefault(line => line.Product.Name == "Aether Studio 16 32/2048")?.Quantity ?? 0;
        Assert.Equal(previous + 2, Assert.Single(resumed.Cart!.Lines, line => line.Product.Name == "Aether Studio 16 32/2048").Quantity);

        var duplicate = await SendAsync(otherConversation, "de este producto Aether Studio 16 32/2048");
        Assert.False(duplicate.CartChanged);
        Assert.Equal(3, (await owner.GetFromJsonAsync<CartDto>("/api/cart", Ct))!.ItemCount);

        async Task<AssistantReply> SendAsync(Guid id, string text)
        {
            using var sent = await owner.PostAsJsonAsync($"/api/conversations/{id}/messages",
                new SendMessageRequest(text, "text", LlmProviders.Ollama), Ct);
            return await ShopApi.ReadAsync<AssistantReply>(sent);
        }
    }

    [Fact]
    public async Task SendMessage_RemovePreviouslyAddedUnit_UsesLatestMutationInTheSameChat()
    {
        await using var factory = WithClient(new ScriptedClient(), new ScriptedClient());
        using var client = SessionClient(factory);
        var chat = await CreateAsync(client);
        var otherChat = await CreateAsync(client);
        const string request = "elimina la unidad que agregaste";
        await SendAsync(chat, "quiero una unidad de Vanta Keys Edge 75%");
        await SendAsync(chat, "quiero una unidad de Aether Studio 16 32/2048");
        var added = await SendAsync(chat, "quiero agregar una unidad más del Aether");
        Assert.Equal(3, added.Cart!.ItemCount);
        await SendAsync(chat, "qué tengo en mi carrito");
        Assert.False((await SendAsync(otherChat, request)).CartChanged);

        var updated = await SendAsync(chat, request);
        Assert.True(updated.CartChanged);
        Assert.Equal(2, updated.Cart!.Lines.Count);
        Assert.All(updated.Cart.Lines, line => Assert.Equal(1, line.Quantity));
        Assert.Contains("Aether Studio 16 32/2048", updated.Message);
        Assert.False((await SendAsync(chat, request)).CartChanged);
        Assert.Equal(2, (await client.GetFromJsonAsync<CartDto>("/api/cart", Ct))!.ItemCount);

        async Task<AssistantReply> SendAsync(Guid conversation, string text)
        {
            using var sent = await client.PostAsJsonAsync($"/api/conversations/{conversation}/messages",
                new SendMessageRequest(text, "text", LlmProviders.Ollama), Ct);
            var reply = await ShopApi.ReadAsync<AssistantReply>(sent);
            Assert.False(reply.Degraded);
            return reply;
        }
    }

    [Fact]
    public async Task SendMessage_UndoCartChange_RestoresPreviousQuantityOnceInTheSameChat()
    {
        await using var factory = WithClient(new ScriptedClient(), new ScriptedClient());
        using var client = SessionClient(factory);
        var chat = await CreateAsync(client);
        var otherChat = await CreateAsync(client);
        const string undo = "me arrepentí, deshacé el último cambio";

        Assert.Equal(2, (await SendAsync(chat, "quiero dos unidades de Aether Studio 16 32/2048")).Cart!.ItemCount);
        Assert.Equal(3, (await SendAsync(chat, "quiero agregar una unidad más del Aether")).Cart!.ItemCount);
        for (var i = 0; i < 6; i++)
        {
            Assert.Equal(3, (await SendAsync(chat, "qué tengo en mi carrito")).Cart!.ItemCount);
        }
        Assert.False((await SendAsync(otherChat, undo)).CartChanged);

        var restored = await SendAsync(chat, undo);
        Assert.True(restored.CartChanged);
        Assert.Equal(2, Assert.Single(restored.Cart!.Lines).Quantity);
        Assert.Equal(2 * restored.Cart.Lines[0].UnitPrice, restored.Cart.Subtotal);
        var run = await client.GetFromJsonAsync<AgentRunDto>($"/api/agent-runs/{restored.RunId}", Ct);
        Assert.Null(Assert.Single(run!.Steps, step => step.ToolName == "undo_cart_change").Error);

        Assert.False((await SendAsync(chat, undo)).CartChanged);
        Assert.Equal(2, (await client.GetFromJsonAsync<CartDto>("/api/cart", Ct))!.ItemCount);

        Task<AssistantReply> SendAsync(Guid conversation, string text) => SendOllamaCartMessageAsync(client, conversation, text);
    }

    [Fact]
    public async Task SendMessage_UndoCartChange_RestoresRemovedLineAndRejectsOutdatedChange()
    {
        await using var factory = WithClient(new ScriptedClient(), new ScriptedClient());
        using var client = SessionClient(factory);
        var chat = await CreateAsync(client);
        const string undo = "deshacé lo último que hiciste";

        var initial = await SendAsync("quiero dos unidades de Aether Studio 16 32/2048");
        var productId = Assert.Single(initial.Cart!.Lines).Product.ProductId;
        Assert.Equal(0, (await SendAsync("eliminá el Aether del carrito")).Cart!.ItemCount);
        Assert.Equal(2, (await SendAsync(undo)).Cart!.ItemCount);
        Assert.Equal(4, (await SendAsync("quiero cuatro unidades del Aether")).Cart!.ItemCount);
        using var changed = await client.PostAsJsonAsync("/api/cart/items", new AddCartItemRequest(productId, 1), Ct);
        Assert.Equal(5, (await ShopApi.ReadAsync<CartDto>(changed)).ItemCount);

        var rejected = await SendAsync(undo);
        Assert.False(rejected.CartChanged);
        Assert.Contains("El carrito cambió", rejected.Message);
        Assert.Equal(5, rejected.Cart!.ItemCount);
        Assert.Equal(5, (await client.GetFromJsonAsync<CartDto>("/api/cart", Ct))!.ItemCount);

        Task<AssistantReply> SendAsync(string text) => SendOllamaCartMessageAsync(client, chat, text);
    }

    private async Task<AssistantReply> SendOllamaCartMessageAsync(HttpClient client, Guid conversation, string text)
    {
        using var sent = await client.PostAsJsonAsync($"/api/conversations/{conversation}/messages",
            new SendMessageRequest(text, "text", LlmProviders.Ollama), Ct);
        var reply = await ShopApi.ReadAsync<AssistantReply>(sent);
        Assert.False(reply.Degraded);
        return reply;
    }

    [Fact]
    public async Task SendMessage_CartEdits_UseAbsoluteAndRelativeQuantitiesInTheSession()
    {
        await using var factory = WithClient(new ScriptedClient(), new ScriptedClient());
        using var owner = SessionClient(factory);
        using var stranger = SessionClient(factory);
        var conversation = await CreateAsync(owner);
        const string aether = "Aether Studio 16 32/2048";

        var initial = await SendAsync($"quiero dos unidades de {aether}");
        Assert.Equal(2, Assert.Single(initial.Cart!.Lines).Quantity);
        Assert.True(initial.CartChanged);
        var added = await SendAsync($"quiero agregar una unidad mas de {aether}");
        Assert.Equal(3, Assert.Single(added.Cart!.Lines).Quantity);
        Assert.Contains("Ahora tenés 3", added.Message);

        var replaced = await SendAsync("quiero cuatro unidades del Aether");
        Assert.Equal(4, Assert.Single(replaced.Cart!.Lines).Quantity);
        Assert.Contains("Actualicé el carrito", replaced.Message);
        var run = await owner.GetFromJsonAsync<AgentRunDto>($"/api/agent-runs/{replaced.RunId}", Ct);
        var edit = Assert.Single(run!.Steps, step => step.ToolName == "edit_cart_item");
        Assert.Null(edit.Error);
        Assert.Equal("set", edit.Args!.Value.GetProperty("operation").GetString());
        Assert.Equal(4, edit.Args.Value.GetProperty("remaining").GetInt32());
        var reduced = await SendAsync("quitá dos unidades del Aether");
        Assert.Equal(2, Assert.Single(reduced.Cart!.Lines).Quantity);
        Assert.Equal(2 * reduced.Cart.Lines[0].UnitPrice, reduced.Cart.Subtotal);

        var rejected = await SendAsync("restá tres unidades del Aether");
        Assert.False(rejected.CartChanged);
        Assert.Contains("solo tiene 2 unidades", rejected.Message);
        Assert.Equal(2, Assert.Single(rejected.Cart!.Lines).Quantity);

        var removed = await SendAsync("eliminá el Aether del carrito");
        Assert.True(removed.CartChanged);
        Assert.Empty(removed.Cart!.Lines);
        Assert.Equal(0, removed.Cart.Subtotal);
        Assert.Empty((await stranger.GetFromJsonAsync<CartDto>("/api/cart", Ct))!.Lines);

        async Task<AssistantReply> SendAsync(string text)
        {
            using var sent = await owner.PostAsJsonAsync($"/api/conversations/{conversation}/messages",
                new SendMessageRequest(text, "text", LlmProviders.Ollama), Ct);
            var reply = await ShopApi.ReadAsync<AssistantReply>(sent);
            Assert.False(reply.Degraded);
            return reply;
        }
    }

    [Fact]
    public async Task SendMessage_CartRecommendations_KeepExistingItemsAndPreserveOptionPositions()
    {
        await using var factory = WithClient(new ScriptedClient(), new ScriptedClient());
        using var client = SessionClient(factory);
        var conversation = await CreateAsync(client);
        var firstItem = await SendAsync("quiero agregar al carrito el Vanta Keys Edge 75%");
        Assert.Equal("Vanta Keys Edge 75%", Assert.Single(firstItem.Cart!.Lines).Product.Name);

        var view = await SendAsync("¿Qué tengo en el carrito?");
        Assert.Equal("checkout", view.NextAction);
        Assert.Equal(1, view.Cart!.ItemCount);

        var currency = await SendAsync("quiero agregar una laptop mayor a 1000 y menor a 1500 pesos");
        Assert.False(currency.Degraded);
        Assert.Empty(currency.Products);
        Assert.Contains("en dólares", currency.Message);
        var confirmedBudget = await SendAsync("en dólares");
        Assert.NotEmpty(confirmedBudget.Products);
        Assert.All(confirmedBudget.Products, product => Assert.InRange(product.CurrentPrice, 1000.01m, 1499.99m));

        var choices = await SendAsync("quiero agregar una laptop al carrito, recomendame laptops de mas de 1000 y menos de 1500");
        Assert.False(choices.CartChanged);
        Assert.True(choices.Products.Count >= 2);
        Assert.All(choices.Products, product =>
        {
            Assert.Equal("Laptops", product.Category);
            Assert.InRange(product.CurrentPrice, 1000.01m, 1499.99m);
        });
        Assert.Equal(1, (await client.GetFromJsonAsync<CartDto>("/api/cart", Ct))!.ItemCount);

        var first = await SendAsync("agregá la primera al carrito");
        Assert.Equal(2, first.Cart!.ItemCount);
        await SendAsync("¿Qué tengo en el carrito?");
        var second = await SendAsync("agregá la segunda al carrito");
        Assert.Equal("checkout", second.NextAction);
        Assert.Equal(3, second.Cart!.ItemCount);
        Assert.Contains(second.Cart.Lines, line => line.Product.ProductId == choices.Products[0].ProductId);
        Assert.Contains(second.Cart.Lines, line => line.Product.ProductId == choices.Products[1].ProductId);
        Assert.Empty((await client.GetFromJsonAsync<OrderSummaryDto[]>("/api/orders", Ct))!);

        async Task<AssistantReply> SendAsync(string text)
        {
            using var sent = await client.PostAsJsonAsync($"/api/conversations/{conversation}/messages",
                new SendMessageRequest(text, "text", LlmProviders.Ollama), Ct);
            return await ShopApi.ReadAsync<AssistantReply>(sent);
        }
    }

    [Fact]
    public async Task SendMessage_OllamaCanCheckStockAddReadCartAndOfferCheckoutWithoutCreatingAnOrder()
    {
        await using var lookup = fixture.CreateDbContext();
        var productId = await lookup.Db.Products.Where(product => product.Inventory.Sum(stock => stock.AvailableQty) > 0)
            .OrderBy(product => product.ProductId).Select(product => product.ProductId).FirstAsync(Ct);
        var local = new ScriptedClient(_ => Plan($$"""{"action":"stock","productId":"{{productId}}"}"""));
        await using var factory = WithClient(new ScriptedClient(), local);
        using var owner = SessionClient(factory);
        var conversation = await CreateAsync(owner);

        var empty = await SendAsync("Quiero continuar con la compra");
        Assert.Equal("cart", empty.NextAction);
        Assert.Empty(empty.Cart!.Lines);

        var stock = await SendAsync($"¿Cuánto stock tiene {productId}?");
        Assert.Contains("disponible", stock.Message);
        Assert.Equal(productId, Assert.Single(stock.Products).ProductId);
        Assert.False(stock.CartChanged);

        var added = await SendAsync("Agregá el primero al carrito");
        Assert.True(added.CartChanged);
        Assert.Equal(productId, Assert.Single(added.Cart!.Lines).Product.ProductId);
        var addedTrace = await owner.GetFromJsonAsync<AgentRunDto>($"/api/agent-runs/{added.RunId}", Ct);
        Assert.Collection(addedTrace!.Steps,
            step => Assert.Equal("get_product_details", step.ToolName),
            step => Assert.Equal("add_to_cart", step.ToolName));

        var view = await SendAsync("¿Qué tengo en mi carrito?");
        Assert.Equal("checkout", view.NextAction);
        Assert.False(view.CartChanged);
        Assert.Equal(added.Cart.Subtotal, view.Cart!.Subtotal);
        Assert.Equal(productId, Assert.Single(view.Cart.Lines).Product.ProductId);

        var checkout = await SendAsync("Ahora quiero confirmar la compra");
        Assert.Equal("checkout", checkout.NextAction);
        Assert.False(checkout.CartChanged);
        Assert.Empty((await owner.GetFromJsonAsync<OrderSummaryDto[]>("/api/orders", Ct))!);
        var trace = await owner.GetFromJsonAsync<AgentRunDto>($"/api/agent-runs/{checkout.RunId}", Ct);
        Assert.Equal("get_cart", Assert.Single(trace!.Steps).ToolName);

        async Task<AssistantReply> SendAsync(string text)
        {
            using var sent = await owner.PostAsJsonAsync($"/api/conversations/{conversation}/messages",
                new SendMessageRequest(text, "text", LlmProviders.Ollama), Ct);
            return await ShopApi.ReadAsync<AssistantReply>(sent);
        }
    }

    [Fact]
    public async Task SendMessage_UnverifiedCheckoutAction_IsNotExposed()
    {
        var fake = new ScriptedClient(_ => Call("respond", new Dictionary<string, object?>
        {
            ["message"] = "Podés revisar tu compra.", ["productIds"] = Array.Empty<string>(), ["nextAction"] = "checkout",
        }));
        await using var factory = WithClient(fake);
        using var client = SessionClient(factory);
        var conversation = await CreateAsync(client);
        using var sent = await client.PostAsJsonAsync($"/api/conversations/{conversation}/messages",
            new SendMessageRequest("Quiero comprar", "text"), Ct);
        var reply = await ShopApi.ReadAsync<AssistantReply>(sent);
        Assert.Null(reply.NextAction);
    }

    [Fact]
    public async Task SendMessage_ProviderCanChangeWithinConversation_UsesSelectedClientAndRecordsTrace()
    {
        await using var factory = WithClient(
            new ScriptedClient(_ => Reply("Respuesta Gemini")),
            new ScriptedClient(messages =>
            {
                Assert.DoesNotContain(messages, message => message.Role == ChatRole.Assistant);
                return Plan("""{"action":"agent"}""");
            }, messages =>
            {
                Assert.Contains(messages, message => message.Role == ChatRole.Assistant && message.Text == "Respuesta Gemini");
                return Reply("Respuesta local");
            }));
        using var client = SessionClient(factory);
        var conversation = await CreateAsync(client);
        var path = $"/api/conversations/{conversation}/messages";
        var turns = new[] { (LlmProviders.Gemini, "Respuesta Gemini"), (LlmProviders.Ollama, "Respuesta local") };

        foreach (var (provider, expected) in turns)
        {
            using var sent = await client.PostAsJsonAsync(path, new SendMessageRequest("Tengo una consulta", "text", provider), Ct);
            var reply = await ShopApi.ReadAsync<AssistantReply>(sent);
            var trace = await client.GetFromJsonAsync<AgentRunDto>($"/api/agent-runs/{reply.RunId}", Ct);
            Assert.False(reply.Degraded);
            Assert.Equal(expected, reply.Message);
            Assert.Equal(provider, trace!.Provider);
        }
    }

    [Fact]
    public async Task SendMessage_UnknownProvider_ReturnsValidationError()
    {
        await using var factory = WithClient(new ScriptedClient());
        using var client = SessionClient(factory);
        var conversation = await CreateAsync(client);

        using var sent = await client.PostAsJsonAsync($"/api/conversations/{conversation}/messages",
            new SendMessageRequest("Tengo una consulta", "text", "unknown"), Ct);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, sent.StatusCode);
        Assert.Contains("provider", await sent.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
    }

    [Fact]
    public async Task SendMessage_OllamaCheapestUsbCLaptop_ReturnsCurrentCatalogResult()
    {
        var local = new ScriptedClient(_ => Plan("""
            {"action":"search","filters":{"category":"Laptops","sort":"price_asc","limit":1,"specFilters":[{"name":"USB-C Charging","value":"Yes"}]}}
            """));
        await using var factory = WithClient(new ScriptedClient(), local);
        using var client = SessionClient(factory);
        var conversation = await CreateAsync(client);
        using var sent = await client.PostAsJsonAsync($"/api/conversations/{conversation}/messages",
            new SendMessageRequest("quiero una laptop con usb-c, la mas barata", "text", LlmProviders.Ollama), Ct);

        var reply = await ShopApi.ReadAsync<AssistantReply>(sent);
        var item = Assert.Single(reply.Products);
        Assert.False(reply.Degraded);
        Assert.Equal("MN-LAP-0021", item.ProductId);
        Assert.Equal(560.78m, item.CurrentPrice);
        Assert.True(item.Availability.AvailableQty > 0);
        var trace = await client.GetFromJsonAsync<AgentRunDto>($"/api/agent-runs/{reply.RunId}", Ct);
        Assert.Collection(trace!.Steps, step => Assert.Equal("llm", step.Kind),
            step => Assert.Equal("search_products", step.ToolName));
    }

    [Theory]
    [InlineData("laptops de 14 pulgadas de precio entre 800 y 1200 dolares",
        """{"action":"search","filters":{"category":"Laptops","minPrice":800,"maxPrice":1200,"specFilters":[{"name":"Screen Size","min":14,"max":14}]}}""", false)]
    [InlineData("son muy caras, recomendame 5 laptops de 14 pulgadas que no sean atlas",
        """{"action":"search","filters":{"category":"Laptops","excludeBrand":"Atlas","sort":"price_asc","limit":5,"specFilters":[{"name":"Screen Size","min":14,"max":14}]}}""", true)]
    public async Task SendMessage_OllamaLaptopSearch_UsesOnePlanAndAppliesCatalogFilters(string query, string json, bool excludeAtlas)
    {
        var fake = new ScriptedClient(_ => new ChatResponse(new ChatMessage(ChatRole.Assistant, json)));
        await using var factory = WithClient(new ScriptedClient(), fake);
        using var client = SessionClient(factory);
        var conversation = await CreateAsync(client);
        using var sent = await client.PostAsJsonAsync($"/api/conversations/{conversation}/messages",
            new SendMessageRequest(query, "text", LlmProviders.Ollama), Ct);

        var reply = await ShopApi.ReadAsync<AssistantReply>(sent);
        Assert.False(reply.Degraded);
        Assert.NotEmpty(reply.Products);
        await using var lookup = fixture.CreateDbContext();
        var ids = reply.Products.Select(p => p.ProductId).ToArray();
        var screenMatches = await lookup.Db.ProductSpecs.CountAsync(s =>
            ids.Contains(s.ProductId) && s.AttributeName == "Screen Size" && s.ValueNumber == 14, Ct);
        Assert.Equal(ids.Length, screenMatches);
        if (excludeAtlas)
        {
            Assert.Equal(5, reply.Products.Count);
            Assert.All(reply.Products, p => Assert.NotEqual("Atlas", p.Brand));
            Assert.Equal(reply.Products.Select(p => p.CurrentPrice).Order(), reply.Products.Select(p => p.CurrentPrice));
        }
        else
        {
            Assert.All(reply.Products, p => Assert.InRange(p.CurrentPrice, 800m, 1200m));
        }

        var trace = await client.GetFromJsonAsync<AgentRunDto>($"/api/agent-runs/{reply.RunId}", Ct);
        Assert.Collection(trace!.Steps, step => Assert.Equal("llm", step.Kind),
            step => Assert.Equal("search_products", step.ToolName));
    }

    [Theory]
    [InlineData("quiero una laptop mayor a 1500 pesos", "Laptops", 1500, true)]
    [InlineData("busco auriculares hasta 150 UYU", "Headphones", 150, false)]
    public async Task SendMessage_PesoBudgetWithOneBound_ClarifiesCurrencyAndKeepsTheLimit(
        string question, string category, int limit, bool minimum)
    {
        await using var factory = WithClient(new ScriptedClient(), new ScriptedClient());
        using var client = SessionClient(factory);
        var conversation = await CreateAsync(client);

        var clarification = await SendAsync(question);
        Assert.False(clarification.Degraded);
        Assert.Empty(clarification.Products);
        Assert.False(clarification.CartChanged);
        Assert.Contains("en dólares", clarification.Message);

        var results = await SendAsync("en dólares");
        Assert.False(results.Degraded);
        Assert.NotEmpty(results.Products);
        Assert.All(results.Products, product =>
        {
            Assert.Equal(category, product.Category);
            Assert.True(minimum ? product.CurrentPrice > limit : product.CurrentPrice <= limit);
        });
        Assert.False(results.CartChanged);

        async Task<AssistantReply> SendAsync(string text)
        {
            using var sent = await client.PostAsJsonAsync($"/api/conversations/{conversation}/messages",
                new SendMessageRequest(text, "text", LlmProviders.Ollama), Ct);
            return await ShopApi.ReadAsync<AssistantReply>(sent);
        }
    }

    [Theory]
    [InlineData("quiero una laptop de 16 pulgadas que no valga mas de 1000 dolares", "minPrice", false)]
    [InlineData("laptop de 16 pulgadas mayores a 1000?", "maxPrice", true)]
    public async Task SendMessage_OllamaLaptopBudget_CorrectsAnInvertedPriceBound(string query, string wrongKey, bool expectsProducts)
    {
        var local = new ScriptedClient(_ => Plan($$"""
            {"action":"search","filters":{"category":"Laptops","{{wrongKey}}":1000} }
            """));
        await using var factory = WithClient(new ScriptedClient(), local);
        using var client = SessionClient(factory);
        var conversation = await CreateAsync(client);
        using var sent = await client.PostAsJsonAsync($"/api/conversations/{conversation}/messages",
            new SendMessageRequest(query, "text", LlmProviders.Ollama), Ct);
        var reply = await ShopApi.ReadAsync<AssistantReply>(sent);
        Assert.False(reply.Degraded);
        var trace = await client.GetFromJsonAsync<AgentRunDto>($"/api/agent-runs/{reply.RunId}", Ct);
        var args = Assert.Single(trace!.Steps, step => step.ToolName == "search_products").Args!.Value;
        Assert.Equal(JsonValueKind.Null, args.GetProperty(wrongKey).ValueKind);
        var size = Assert.Single(args.GetProperty("specs").EnumerateArray());
        Assert.Equal(16m, size.GetProperty("min").GetDecimal());
        Assert.Equal(16m, size.GetProperty("max").GetDecimal());
        if (expectsProducts)
        {
            Assert.NotEmpty(reply.Products);
            Assert.All(reply.Products, product => Assert.True(product.CurrentPrice > 1000m));
            Assert.Equal(1000.01m, args.GetProperty("minPrice").GetDecimal());
        }
        else
        {
            Assert.Empty(reply.Products);
            Assert.Equal(1000m, args.GetProperty("maxPrice").GetDecimal());
        }
    }

    [Theory]
    [InlineData("Laptop 14 pulgadas.", "voice")]
    [InlineData("¿Tenés notebooks de catorce pulgadas?", "text")]
    public async Task SendMessage_EquivalentLaptopRequests_UseFiltersFromModel(string query, string inputMode)
    {
        var local = new ScriptedClient(messages =>
        {
            Assert.Equal(query, messages.Last().Text);
            return Plan("""
                {"action":"search","filters":{"category":"Laptops","specFilters":[{"name":"Screen Size","min":14,"max":14}]}}
                """);
        });
        await using var factory = WithClient(new ScriptedClient(), local);
        using var client = SessionClient(factory);
        var conversation = await CreateAsync(client);
        using var sent = await client.PostAsJsonAsync($"/api/conversations/{conversation}/messages",
            new SendMessageRequest(query, inputMode, LlmProviders.Ollama), Ct);

        var reply = await ShopApi.ReadAsync<AssistantReply>(sent);
        Assert.False(reply.Degraded);
        Assert.NotEmpty(reply.Products);
        Assert.All(reply.Products, product => Assert.True(product.Availability.AvailableQty > 0));
        var ids = reply.Products.Select(product => product.ProductId).ToArray();
        await using var lookup = fixture.CreateDbContext();
        var matches = await lookup.Db.ProductSpecs.CountAsync(spec =>
            ids.Contains(spec.ProductId) && spec.AttributeName == "Screen Size" && spec.ValueNumber == 14, Ct);
        Assert.Equal(ids.Length, matches);

        var trace = await client.GetFromJsonAsync<AgentRunDto>($"/api/agent-runs/{reply.RunId}", Ct);
        Assert.Collection(trace!.Steps, step => Assert.Equal("llm", step.Kind),
            step => Assert.Equal("search_products", step.ToolName));
    }

    [Fact]
    public async Task SendMessage_OllamaFollowUpRetainsVerifiedFilters_InTheSameConversationOnly()
    {
        var local = new ScriptedClient(
            _ => Plan("""{"action":"search","filters":{"category":"Laptops","specFilters":[{"name":"USB-C Charging","value":"Yes"}]}}"""),
            _ => Plan("""{"action":"search","filters":{"maxPrice":1500}}"""),
            _ => Plan("""{"action":"search","filters":{"category":"Headphones","specFilters":[{"name":"Wireless","value":"Yes"}]}}"""),
            _ => Plan("""{"action":"refine","filters":{"maxPrice":1500}}"""));
        await using var factory = WithClient(new ScriptedClient(), local);
        using var client = SessionClient(factory);
        var conversation = await CreateAsync(client);

        var initial = await SendAsync(conversation, "Busco laptops con USB-C");
        Assert.NotEmpty(initial.Products);

        var refined = await SendAsync(conversation, "Por menos de 1500");
        Assert.False(refined.Degraded);
        Assert.NotEmpty(refined.Products);
        Assert.Contains("Mantuve el filtro de carga por USB-C", refined.Message);
        Assert.All(refined.Products, product => Assert.InRange(product.CurrentPrice, 0m, 1500m));
        var trace = await client.GetFromJsonAsync<AgentRunDto>($"/api/agent-runs/{refined.RunId}", Ct);
        var step = Assert.Single(trace!.Steps, item => item.ToolName == "search_products");
        var args = step.Args!.Value;
        Assert.Equal(1500m, args.GetProperty("maxPrice").GetDecimal());
        Assert.Equal("USB-C Charging", args.GetProperty("specs")[0].GetProperty("name").GetString());

        var newSearch = await SendAsync(conversation, "Busco auriculares inalámbricos");
        Assert.NotEmpty(newSearch.Products);
        Assert.All(newSearch.Products, product => Assert.Equal("Headphones", product.Category));

        var otherConversation = await CreateAsync(client);
        var unrelated = await SendAsync(otherConversation, "Por menos de 1500");
        Assert.Empty(unrelated.Products);
        Assert.Contains("Qué tipo de producto", unrelated.Message);

        async Task<AssistantReply> SendAsync(Guid id, string text)
        {
            using var sent = await client.PostAsJsonAsync($"/api/conversations/{id}/messages",
                new SendMessageRequest(text, "text", LlmProviders.Ollama), Ct);
            return await ShopApi.ReadAsync<AssistantReply>(sent);
        }
    }

    [Fact]
    public async Task SendMessage_OllamaNewLaptopSearch_DoesNotCarryOldBudgetAndClarifiesMissingUnits()
    {
        var local = new ScriptedClient(
            _ => Plan("""{"action":"search","filters":{"category":"Laptops","specFilters":[{"name":"Screen Size","min":14,"max":14}]}}"""),
            _ => Plan("""{"action":"search","filters":{"category":"Laptops","maxPrice":1000}}"""),
            messages =>
            {
                Assert.Equal(2, messages.Count());
                Assert.Contains("con filtro de pantalla", messages.First().Text);
                return Plan("""{"action":"refine","filters":{"maxPrice":16}}""");
            },
            _ => Plan("""{"action":"refine","filters":{"category":"Laptops"}}"""));
        await using var factory = WithClient(new ScriptedClient(), local);
        using var client = SessionClient(factory);
        var conversation = await CreateAsync(client);

        Assert.NotEmpty((await SendAsync("quiero laptops de 14 pulgadas")).Products);
        var underBudget = await SendAsync("menores de 1000");
        Assert.NotEmpty(underBudget.Products);
        Assert.All(underBudget.Products, product => Assert.InRange(product.CurrentPrice, 0m, 1000m));

        var ambiguous = await SendAsync("menos de 16");
        Assert.False(ambiguous.Degraded);
        Assert.Contains("pulgadas de pantalla", ambiguous.ClarificationQuestion);
        var ambiguousTrace = await client.GetFromJsonAsync<AgentRunDto>($"/api/agent-runs/{ambiguous.RunId}", Ct);
        Assert.Equal("llm", Assert.Single(ambiguousTrace!.Steps).Kind);

        var fresh = await SendAsync("quiero laptop de 16 pulgadas");
        Assert.NotEmpty(fresh.Products);
        var trace = await client.GetFromJsonAsync<AgentRunDto>($"/api/agent-runs/{fresh.RunId}", Ct);
        var search = Assert.Single(trace!.Steps, step => step.ToolName == "search_products");
        var filters = search.Args!.Value;
        Assert.Equal(JsonValueKind.Null, filters.GetProperty("maxPrice").ValueKind);
        var size = filters.GetProperty("specs")[0];
        Assert.Equal(16m, size.GetProperty("min").GetDecimal());
        Assert.Equal(16m, size.GetProperty("max").GetDecimal());

        async Task<AssistantReply> SendAsync(string text)
        {
            using var sent = await client.PostAsJsonAsync($"/api/conversations/{conversation}/messages",
                new SendMessageRequest(text, "text", LlmProviders.Ollama), Ct);
            return await ShopApi.ReadAsync<AssistantReply>(sent);
        }
    }

    [Fact]
    public async Task SendMessage_UnknownCatalogBrand_ExplainsThatBrandIsUnavailable()
    {
        var local = new ScriptedClient(_ => Plan("""{"action":"search","filters":{"category":"Laptops","brand":"HP"}}"""));
        await using var factory = WithClient(new ScriptedClient(), local);
        using var client = SessionClient(factory);
        var conversation = await CreateAsync(client);
        using var sent = await client.PostAsJsonAsync($"/api/conversations/{conversation}/messages",
            new SendMessageRequest("una laptop HP", "text", LlmProviders.Ollama), Ct);

        var reply = await ShopApi.ReadAsync<AssistantReply>(sent);
        Assert.False(reply.Degraded);
        Assert.Empty(reply.Products);
        Assert.Contains("La marca solicitada no figura en el catálogo", reply.Message);
    }

    [Fact]
    public async Task SendMessage_ComparisonCategory_BrowsesRegisteredAttributesAndRetainsFilters()
    {
        await using var factory = WithClient(new ScriptedClient(), new ScriptedClient());
        using var client = SessionClient(factory);
        var conversation = await CreateAsync(client);

        await SendAsync("Quiero comparar productos");
        var category = await SendAsync("keyboards");
        Assert.False(category.Degraded);
        Assert.Contains("Tipo de switch", category.Message);
        Assert.Contains("Distribución de teclas", category.Message);
        Assert.NotEmpty(category.Products);
        Assert.All(category.Products, product => Assert.Equal("Keyboards", product.Category));
        await SendAsync("inalambricos");
        var filtered = await SendAsync("con RGB");
        Assert.NotEmpty(filtered.Products);
        var ids = filtered.Products.Select(product => product.ProductId).ToArray();
        await using var lookup = fixture.CreateDbContext();
        var matches = await lookup.Db.ProductSpecs.Where(spec => ids.Contains(spec.ProductId) &&
            ((spec.AttributeName == "Wireless" && spec.ValueText == "Yes") ||
             (spec.AttributeName == "Backlight" && spec.ValueText == "RGB"))).CountAsync(Ct);
        Assert.Equal(ids.Length * 2, matches);

        var details = await SendAsync("¿Qué atributos tiene la primera?");
        Assert.Equal(ids[0], Assert.Single(details.Products).ProductId);
        Assert.Contains("Retroiluminación: RGB", details.Message);
        if (ids.Length >= 2)
        {
            var comparison = await SendAsync("compará las dos primeras");
            Assert.Equal(ids.Take(2), comparison.Comparison!.ProductIds);
        }

        async Task<AssistantReply> SendAsync(string text)
        {
            using var sent = await client.PostAsJsonAsync($"/api/conversations/{conversation}/messages",
                new SendMessageRequest(text, "text", LlmProviders.Ollama), Ct);
            return await ShopApi.ReadAsync<AssistantReply>(sent);
        }
    }

    [Fact]
    public async Task SendMessage_OllamaComparison_RemembersOneChoiceAndSwitchesTasks()
    {
        var local = new ScriptedClient(messages =>
        {
            Assert.Contains("comparación pendiente", messages.First().Text);
            return Plan("""{"action":"search","filters":{"category":"Headphones","limit":1,"minPrice":0,"maxPrice":0}}""");
        });
        await using var factory = WithClient(new ScriptedClient(), local);
        using var client = SessionClient(factory);
        var conversation = await CreateAsync(client);
        await using var lookup = fixture.CreateDbContext();
        var ids = await lookup.Db.Products.Where(product => product.Active && product.CategoryId == "CAT02")
            .OrderBy(product => product.ProductId).Select(product => product.ProductId).Take(2).ToArrayAsync(Ct);

        var open = await SendAsync("quiero comparar laptops");
        Assert.Contains("¿Qué laptop", open.ClarificationQuestion);
        var first = await SendAsync("NovaTech Core 16 32/512");
        var firstId = Assert.Single(first.Products).ProductId;
        Assert.Equal("NovaTech Core 16 32/512", first.Products[0].Name);
        Assert.Contains("otro modelo", first.ClarificationQuestion);
        var completed = await SendAsync("con Atlas Air 14 24/1024");
        Assert.Equal(firstId, completed.Comparison!.ProductIds[0]);
        Assert.Equal("Atlas Air 14 24/1024", completed.Products[1].Name);
        Assert.Contains(completed.Comparison.Rows, row => row.Attribute == "Stock");

        await SendAsync("quiero comparar laptops");
        await SendAsync(ids[0]);
        var switched = await SendAsync("mejor quiero ver auriculares que estén disponibles");
        Assert.Equal("Headphones", Assert.Single(switched.Products).Category);
        Assert.Null(switched.Comparison);
        await SendAsync("quiero comparar laptops");
        var fresh = await SendAsync(ids[1]);
        Assert.Null(fresh.Comparison);
        Assert.Equal(ids[1], Assert.Single(fresh.Products).ProductId);

        async Task<AssistantReply> SendAsync(string text)
        {
            using var sent = await client.PostAsJsonAsync($"/api/conversations/{conversation}/messages",
                new SendMessageRequest(text, "text", LlmProviders.Ollama), Ct);
            return await ShopApi.ReadAsync<AssistantReply>(sent);
        }
    }

    [Fact]
    public async Task SendMessage_ComparisonWithTwoNames_ComparesBothOrRemembersTheUnambiguousProduct()
    {
        await using var factory = WithClient(new ScriptedClient(), new ScriptedClient());
        using var client = SessionClient(factory);
        var conversation = await CreateAsync(client);

        var complete = await SendAsync("Compará el NovaTech Core 16 32/512 y la Atlas Air 14 24/1024");
        Assert.Equal(new[] { "NovaTech Core 16 32/512", "Atlas Air 14 24/1024" },
            complete.Products.Select(product => product.Name));
        Assert.Equal(2, complete.Comparison!.ProductIds.Count);

        var single = await SendAsync("Compará el Quanta Router Air 3000");
        Assert.Null(single.Comparison);
        Assert.Equal("Quanta Router Air 3000", Assert.Single(single.Products).Name);
        Assert.Contains("otro modelo", single.ClarificationQuestion);

        var variants = await SendAsync("Cedar Router Mesh 5400 con este otro Quanta Router Air 3000");
        Assert.Null(variants.Comparison);
        Assert.Equal(2, variants.Products.Count);
        Assert.All(variants.Products, variant => Assert.Equal("Cedar Router Mesh 5400", variant.Name));
        Assert.Contains("Ya tengo Quanta Router Air 3000", variants.Message);
        Assert.All(variants.Products, variant => Assert.Contains(variant.Sku, variants.Message));

        var clarified = await SendAsync("la segunda");
        Assert.Equal(2, clarified.Comparison!.ProductIds.Count);
        Assert.Equal(variants.Products[1].ProductId, clarified.Comparison.ProductIds[0]);
        Assert.Equal("Quanta Router Air 3000", clarified.Products[1].Name);
        Assert.Contains(clarified.Comparison.Rows, row => row.Attribute == "Precio (USD)" && row.Values.Count == 2);

        var repeated = await SendAsync("Cedar Router Mesh 5400 con este otro Quanta Router Air 3000");
        var bySku = await SendAsync(repeated.Products[0].Sku);
        Assert.Equal(repeated.Products[0].ProductId, bySku.Comparison!.ProductIds[0]);
        Assert.Equal(clarified.Comparison.ProductIds[1], bySku.Comparison.ProductIds[1]);

        async Task<AssistantReply> SendAsync(string text)
        {
            using var sent = await client.PostAsJsonAsync($"/api/conversations/{conversation}/messages",
                new SendMessageRequest(text, "text", LlmProviders.Ollama), Ct);
            return await ShopApi.ReadAsync<AssistantReply>(sent);
        }
    }

    [Fact]
    public async Task SendMessage_CompareUsesCatalogTable_PopulatesOneColumnPerProduct()
    {
        await using var lookup = fixture.CreateDbContext();
        var ids = await lookup.Db.Products.Where(product => product.CategoryId == "CAT03")
            .OrderBy(product => product.ProductId).Take(2).Select(product => product.ProductId).ToArrayAsync(Ct);
        var fake = new ScriptedClient(
            _ => Call("compare_products", new Dictionary<string, object?> { ["productIds"] = ids }),
            _ => Call("respond", new Dictionary<string, object?>
            {
                ["message"] = "Podés comparar estas dos opciones.", ["productIds"] = ids, ["comparison"] = true,
            }));
        await using var factory = WithClient(fake);
        using var client = SessionClient(factory);
        var conversation = await CreateAsync(client);

        using var sent = await client.PostAsJsonAsync($"/api/conversations/{conversation}/messages",
            new SendMessageRequest($"Compará {ids[0]} con {ids[1]}", "text"), Ct);
        var reply = await ShopApi.ReadAsync<AssistantReply>(sent);

        Assert.NotNull(reply.Comparison);
        Assert.Equal(ids, reply.Comparison.ProductIds);
        Assert.Contains(reply.Comparison.Rows, row => row.Attribute == "Precio (USD)");
        Assert.All(reply.Comparison.Rows, row => Assert.Equal(2, row.Values.Count));
    }

    [Fact]
    public async Task SendMessage_SessionLimitReached_RejectsAdditionalTurn()
    {
        await using var factory = WithClient(new ScriptedClient());
        using var client = SessionClient(factory);
        using var other = SessionClient(factory);
        var conversation = await CreateAsync(client);
        var otherConversation = await CreateAsync(other);
        var body = new SendMessageRequest(" ", null);
        for (var attempt = 0; attempt < 12; attempt++)
        {
            using var invalid = await client.PostAsJsonAsync($"/api/conversations/{conversation}/messages", body, Ct);
            Assert.Equal(HttpStatusCode.UnprocessableEntity, invalid.StatusCode);
        }

        using var limited = await client.PostAsJsonAsync($"/api/conversations/{conversation}/messages", body, Ct);
        using var independent = await other.PostAsJsonAsync($"/api/conversations/{otherConversation}/messages", body, Ct);

        Assert.Equal(HttpStatusCode.TooManyRequests, limited.StatusCode);
        Assert.Equal(ErrorCodes.RateLimited, await ShopApi.ReadCodeAsync(limited));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, independent.StatusCode);
    }

    private WebApplicationFactory<Program> WithClient(IChatClient fake, IChatClient? local = null)
    {
        fixture.SkipIfUnavailable();
        return fixture.Factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            services.RemoveAllKeyed<IChatClient>(LlmProviders.Gemini);
            services.AddKeyedSingleton(LlmProviders.Gemini, fake);
            services.RemoveAllKeyed<IChatClient>(LlmProviders.Ollama);
            services.AddKeyedSingleton(LlmProviders.Ollama, local ?? new ScriptedClient());
        }));
    }

    private static HttpClient SessionClient(WebApplicationFactory<Program> factory)
    {
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add(Session.HeaderName, Guid.NewGuid().ToString());
        return client;
    }

    private static async Task<Guid> CreateAsync(HttpClient client)
    {
        using var response = await client.PostAsync("/api/conversations", null, Ct);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await ShopApi.ReadAsync<CreateConversationResponse>(response)).ConversationId;
    }

    private static ChatResponse Plan(string json) => new(new ChatMessage(ChatRole.Assistant, json));

    private static ChatResponse Reply(string text, params string[] ids) => Call("respond",
        new Dictionary<string, object?> { ["message"] = text, ["productIds"] = ids });

    private static ChatResponse Call(string name, Dictionary<string, object?> args) =>
        new(new ChatMessage(ChatRole.Assistant, [new FunctionCallContent(Guid.NewGuid().ToString(), name, args)]));

    private sealed class ScriptedClient(params Func<IEnumerable<ChatMessage>, ChatResponse>[] responses) : IChatClient
    {
        private readonly Queue<Func<IEnumerable<ChatMessage>, ChatResponse>> _responses = new(responses);
        public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(_responses.Dequeue()(messages));
        public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages,
            ChatOptions? options = null, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public object? GetService(Type serviceType, object? serviceKey = null) => null;
        public void Dispose() { }
    }
}
