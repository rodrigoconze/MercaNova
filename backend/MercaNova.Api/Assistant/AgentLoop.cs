using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using MercaNova.Api.Assistant.Tools;
using MercaNova.Api.Cart;
using MercaNova.Api.Catalog;
using MercaNova.Api.Configuration;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Options;

namespace MercaNova.Api.Assistant;

internal sealed record AgentTurn(AssistantReply Reply, AgentRunDto Run, ComparisonMemory? PendingComparison = null,
    string? PendingBudget = null, int? PendingAddQuantity = null);

internal sealed class AgentLoop(
    AgentModel model, IEnumerable<IAssistantTool> availableTools, IOptions<AgentOptions> settings, ILogger<AgentLoop> logger)
{
    private const string DegradedMessage = "El asistente no está disponible en este momento. Podés seguir usando el buscador del catálogo.";
    private readonly Dictionary<string, IAssistantTool> _tools = availableTools.ToDictionary(tool => tool.Declaration.Name);

    public async Task<AgentTurn> RunAsync(Guid conversationId, Guid sessionId, string userText,
        List<ChatMessage> messages, string provider, CancellationToken cancellationToken, CatalogSearchMemory? previousSearch = null,
        IReadOnlyList<string>? latestProducts = null, ComparisonMemory? previousComparison = null,
        string? previousBudget = null, int? previousAddQuantity = null, string? lastAddedProductId = null,
        CartChange? undoChange = null)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(settings.Value.TurnTimeoutSeconds));
        var token = timeout.Token;
        var trace = new AgentTrace();
        var products = new Dictionary<string, ProductSummaryDto>(StringComparer.Ordinal);
        var prices = new HashSet<decimal>();
        ComparisonDto? comparison = null;
        ComparisonMemory? pendingComparison = null;
        string? pendingBudget = null;
        int? pendingAddQuantity = null;
        CartDto? changedCart = null;
        CartDto? viewedCart = null;
        string? previousCall = null;
        var corrected = false;
        var currentModel = model.Primary(provider);
        if (previousAddQuantity is >= ShoppingCart.MinQuantity and <= ShoppingCart.MaxQuantity &&
            AddToCartTool.ResumeRequest(userText, previousAddQuantity.Value) is { } resumed)
        {
            userText = resumed;
        }

        var namedRequest = AddToCartTool.ReadNamedRequest(userText);
        var recommendation = previousBudget is not null && CartRecommendation.ConfirmedUsd(userText) ? previousBudget
            : CartRecommendation.FromUnspecifiedAdd(userText) ?? (namedRequest is { } requested
            ? ShoppingRequest.RecommendationClause(userText) ??
                (CartRecommendation.ExactFilters(CartRecommendation.WithoutPesoSuffix(requested.Name)) is not null ? requested.Name : null)
            : CartRecommendation.FromBudgetSearch(userText));
        if (recommendation is not null)
        {
            // Una intención de agregar no selecciona un producto cuando el usuario pide opciones.
            userText = recommendation;
        }

        var explicitAdd = recommendation is null && namedRequest is not null;
        var requestedProductId = explicitAdd ? CatalogSearchPlan.ResolveProduct(userText, latestProducts) : null;
        IList<AITool> declarations = [.. _tools.Values.Select(tool => tool.Declaration), AgentOutput.Declaration];
        messages.Add(new ChatMessage(ChatRole.User, userText));
        var cartTools = new CartToolWorkflow(DispatchFunctionAsync, FindCatalogMatchesAsync,
            id => products.GetValueOrDefault(id), latestProducts);

        try
        {
            if (UndoCartChangeTool.IsExplicitRequest(userText) && _tools.ContainsKey(UndoCartChangeTool.Name))
            {
                return FinishCart(await cartTools.UndoAsync());
            }

            if (ShoppingRequest.WantsCategories(userText) &&
                _tools.TryGetValue(SearchProductsTool.Name, out var categoryTool) && categoryTool is SearchProductsTool catalog)
            {
                return await ShowCategoriesAsync(catalog);
            }

            if (ShoppingRequest.IsHelp(userText))
            {
                return FinishHelp();
            }

            if (ShoppingRequest.WantsCheckout(userText) && _tools.ContainsKey(GetCartTool.Name))
            {
                return FinishCart(await cartTools.SummaryAsync("checkout"));
            }

            if (ShoppingRequest.WantsCartSummary(userText) && _tools.ContainsKey(GetCartTool.Name))
            {
                return FinishCart(await cartTools.SummaryAsync("cart"));
            }

            if (lastAddedProductId is null && CartEditRequest.ReferencesLastAddition(userText))
            {
                return Finish(AgentStop.FinalAnswer, new AgentOutput(
                    "Indicame de qué producto querés quitar una unidad. Por ejemplo: «Quitá una unidad del Aether».",
                    [], null, null), true);
            }

            if (CartEditRequest.Read(userText, lastAddedProductId) is { } edit && _tools.ContainsKey(EditCartItemTool.Name) &&
                _tools.ContainsKey(GetCartTool.Name))
            {
                return FinishCart(await cartTools.EditAsync(edit));
            }

            if (previousAddQuantity is >= ShoppingCart.MinQuantity and <= ShoppingCart.MaxQuantity &&
                namedRequest is null && recommendation is null && userText.Length is >= 3 and <= 120 &&
                _tools.ContainsKey(AddToCartTool.Name) && _tools.ContainsKey(GetProductDetailsTool.Name) &&
                await FindCatalogMatchesAsync(userText, latestProducts) is { } possibleProducts)
            {
                var exact = possibleProducts.Products.Where(product =>
                    product.Name.Equals(userText, StringComparison.OrdinalIgnoreCase) ||
                    product.Sku.Equals(userText, StringComparison.OrdinalIgnoreCase) ||
                    product.ProductId.Equals(userText, StringComparison.OrdinalIgnoreCase)).ToArray();
                if (exact is [var selected])
                {
                    userText = $"Agregá {previousAddQuantity.Value} unidades de {selected.ProductId} al carrito";
                    return FinishCart(await cartTools.AddAsync(selected.ProductId, previousAddQuantity.Value));
                }
                if (exact.Length > 1)
                {
                    return FinishCart(CartToolWorkflow.OfferOptions(exact, previousAddQuantity));
                }
            }

            if (recommendation is not null && CartRecommendation.WithoutPesoSuffix(recommendation) is { } dollarQuery &&
                CartRecommendation.ExactFilters(dollarQuery) is { } filtersForCart &&
                _tools.ContainsKey(SearchProductsTool.Name))
            {
                if (dollarQuery != recommendation.Trim())
                {
                    pendingBudget = dollarQuery;
                    return Finish(AgentStop.FinalAnswer, new AgentOutput(
                        "El catálogo publica los precios en dólares estadounidenses. Si esas cifras eran en USD, decime «en dólares». Si eran en pesos, pasame el rango equivalente en USD.",
                        [], "¿En qué rango de dólares querés buscar?", null), true);
                }

                if (filtersForCart.TryGetValue("minPrice", out var lower) && lower is decimal min &&
                    filtersForCart.TryGetValue("maxPrice", out var upper) && upper is decimal max && min > max)
                {
                    return Finish(AgentStop.FinalAnswer, new AgentOutput(
                        "Ese rango de precios no deja opciones. ¿Qué mínimo y máximo querés usar?", [], null, null), true);
                }

                var choices = await ExecuteToolAsync(SearchProductsTool.Name, filtersForCart);
                if (choices.Error is null)
                {
                    var ids = choices.Products.Select(product => product.ProductId).ToList();
                    return Finish(AgentStop.FinalAnswer, new AgentOutput(ids.Count == 0
                        ? "No encontré productos disponibles con esos filtros. ¿Querés ajustar el presupuesto?"
                        : "Encontré estas opciones. Podés elegir una por su posición o con el botón Agregar al carrito.",
                        ids, null, null), true);
                }
            }

            if (CartRecommendation.MentionsPesos(userText))
            {
                return Finish(AgentStop.FinalAnswer, new AgentOutput(
                    "El catálogo usa dólares estadounidenses. Escribí de nuevo tu búsqueda con el presupuesto equivalente en USD.",
                    [], null, null), true);
            }

            if (provider == LlmProviders.Ollama && requestedProductId is { } currentId &&
                namedRequest is { } direct &&
                (direct.Name.Equals(currentId, StringComparison.OrdinalIgnoreCase) ||
                    ComparisonMemory.IsPositionSelection(direct.Name)) &&
                _tools.ContainsKey(AddToCartTool.Name) && _tools.ContainsKey(GetProductDetailsTool.Name))
            {
                return FinishCart(await cartTools.AddAsync(currentId, direct.Quantity));
            }

            if (explicitAdd && requestedProductId is null && namedRequest is { } named &&
                _tools.ContainsKey(SearchProductsTool.Name) && _tools.ContainsKey(GetCartTool.Name) &&
                _tools.ContainsKey(AddToCartTool.Name) && _tools.ContainsKey(GetProductDetailsTool.Name))
            {
                return FinishCart(await cartTools.AddNamedAsync(named.Name, named.Quantity));
            }

            var codes = ComparisonMemory.ExplicitIds(userText);
            var comparisonOptions = previousComparison?.Options ?? latestProducts?.ToArray();
            var explicitComparison = ComparisonMemory.IsComparisonRequest(userText);
            var selectingForComparison = explicitComparison || previousComparison is not null;
            var categoryMention = CatalogAttributeContext.CategoryMention(userText);
            var categoryOnly = CatalogAttributeContext.CategoryMention(
                explicitComparison ? ComparisonMemory.ComparisonSubject(userText) : userText, entireMessage: true);
            var asksForAttributes = CatalogAttributeContext.AsksForAttributes(userText);
            if (!explicitAdd && asksForAttributes && CatalogSearchPlan.ResolveProduct(userText, comparisonOptions) is { } detailId &&
                _tools.ContainsKey(GetProductDetailsTool.Name))
            {
                var details = await ExecuteToolAsync(GetProductDetailsTool.Name,
                    new Dictionary<string, object?> { ["productId"] = detailId });
                pendingComparison = previousComparison;
                if (details.Specifications is { } specs && products.TryGetValue(detailId, out var selected))
                {
                    var rows = specs.Select(spec => $"• {CatalogAttributeContext.LabelFor(spec.Name)}: " +
                        CatalogAttributeContext.TranslateValue(CompareProductsTool.FormatSpec(spec)));
                    return Finish(AgentStop.FinalAnswer, new AgentOutput(
                        $"Especificaciones de {selected.Name}:\n{string.Join('\n', rows)}", [detailId], null, null), true);
                }

                return Finish(AgentStop.FinalAnswer, new AgentOutput(
                    "No pude identificar ese producto. ¿Podés indicarme su nombre o código?", [], null, null), true);
            }

            var catalogCategory = categoryMention ?? previousComparison?.Category ?? previousSearch?.CategoryId;
            CatalogAttributeContext? attributes = null;
            if (catalogCategory is not null && _tools.TryGetValue(SearchProductsTool.Name, out var attributeTool) &&
                attributeTool is SearchProductsTool catalogAttributes)
            {
                var started = Stopwatch.GetTimestamp();
                attributes = await catalogAttributes.DescribeCategoryAsync(catalogCategory, token);
                if (attributes is not null && (categoryOnly is not null || asksForAttributes))
                {
                    trace.Record("tool", SearchProductsTool.Name, $"{attributes.Name}: {attributes.Attributes.Count} catalog attributes",
                        latencyMs: AgentTrace.ElapsedSince(started));
                }
            }

            if (!explicitAdd && attributes is not null && asksForAttributes)
            {
                pendingComparison = previousComparison;
                return Finish(AgentStop.FinalAnswer, new AgentOutput(attributes.Describe(), [], null, null), true);
            }

            if (!explicitAdd && selectingForComparison && categoryOnly is not null && attributes is not null)
            {
                previousComparison = null;
                return await CompareOptionsAsync(attributes);
            }

            if (!explicitAdd && CatalogAttributeContext.BrowseCategory(userText) is { } browse &&
                _tools.ContainsKey(SearchProductsTool.Name))
            {
                var result = await ExecuteToolAsync(SearchProductsTool.Name,
                    new Dictionary<string, object?> { ["category"] = browse });
                if (result.Error is null)
                {
                    var ids = result.Products.Select(product => product.ProductId).ToList();
                    return Finish(AgentStop.FinalAnswer, new AgentOutput(ids.Count == 0
                        ? "No encontré productos disponibles en esa categoría."
                        : "Encontré estos productos en stock.", ids, null, null), true);
                }
            }

            if (!explicitAdd && previousComparison is not null && attributes?.MatchFilterPhrase(userText) is { } verifiedFilters)
            {
                return await CompareOptionsAsync(attributes, verifiedFilters);
            }

            if (!explicitAdd && ComparisonMemory.IsOpenRequest(userText))
            {
                previousComparison = null;
                return await CompareAsync([]);
            }

            if (!explicitAdd && (selectingForComparison || ComparisonMemory.HasComparisonSeparator(userText)) &&
                ComparisonMemory.SplitTargets(userText) is { Length: >= 2 and <= 4 } namedTargets)
            {
                var resolved = new List<ComparisonSlot>(namedTargets.Length);
                foreach (var target in namedTargets)
                {
                    resolved.Add(await ResolveComparisonTargetAsync(target, comparisonOptions));
                }

                if (resolved.All(slot => slot.ProductIds.Length > 0) ||
                    (explicitComparison && resolved.Any(slot => slot.ProductIds.Length > 0)))
                {
                    return await FinishComparisonAsync(resolved, comparisonOptions);
                }
            }

            if (!explicitAdd && ((explicitComparison && codes.Length > 0) ||
                (previousComparison is not null && ComparisonMemory.IsCodeSelection(userText)) ||
                (selectingForComparison && ComparisonMemory.SelectsFirstTwo(userText))))
            {
                return await CompareAsync(ComparisonMemory.SelectsFirstTwo(userText)
                    ? comparisonOptions?.Take(2).ToArray() ?? [] : codes);
            }

            if (!explicitAdd && explicitComparison && ComparisonMemory.SplitTargets(userText) is [var subject] &&
                ShoppingRequest.ProductName(subject) is { Length: >= 3 and <= 120 } modelName &&
                await FindCatalogMatchesAsync(modelName) is { Products.Count: > 0 } namedMatch)
            {
                return await CompareAsync([subject], namedMatch);
            }

            if (previousComparison is not null && !explicitAdd && !explicitComparison)
            {
                var candidate = ComparisonMemory.SelectionName(userText);
                if (ComparisonMemory.IsPositionSelection(candidate))
                {
                    return await CompareAsync([candidate]);
                }

                var candidateIds = previousComparison.Slots is not null ? comparisonOptions : null;
                if (candidate.Length is >= 3 and <= 120 &&
                    await FindCatalogMatchesAsync(candidate, candidateIds) is { Products.Count: > 0 } match)
                {
                    return await CompareAsync([candidate], match);
                }
            }

            if (ShoppingRequest.PurchaseName(userText) is { } name &&
                _tools.TryGetValue(SearchProductsTool.Name, out var lookup) && lookup is SearchProductsTool search)
            {
                var started = Stopwatch.GetTimestamp();
                var result = await search.FindNameMatchesAsync(name, token);
                trace.Record("tool", SearchProductsTool.Name, result.Summary, latencyMs: AgentTrace.ElapsedSince(started));
                if (result.Products.Count > 0)
                {
                    return FinishCart(CartToolWorkflow.OfferOptions(result.Products));
                }
            }

            if (provider == LlmProviders.Ollama && settings.Value.MaxSteps > 1 &&
                _tools.TryGetValue(SearchProductsTool.Name, out var catalogSearch))
            {
                var hasScreenSize = previousSearch?.HasScreenSize() == true;
                var resolvedProduct = explicitAdd ? requestedProductId : CatalogSearchPlan.ResolveProduct(userText, null);
                var instructions = CatalogSearchPlan.Instructions + "\nBúsqueda activa: " +
                    (previousSearch is null ? "ninguna" : hasScreenSize ? "con filtro de pantalla" : "sin filtro de pantalla");
                if (previousComparison is not null)
                {
                    instructions += "\nHay una comparación pendiente. Ya hay " +
                        (previousComparison.ProductId is null ? "cero productos elegidos." : "un producto elegido.");
                }
                if (attributes is not null)
                {
                    instructions += "\nCategoría y atributos registrados (ejemplos de valores textuales): " +
                        JsonSerializer.Serialize(new { category = attributes.Name, attributes.Attributes }, JsonSerializerOptions.Web);
                }
                if (explicitAdd && resolvedProduct is not null)
                {
                    instructions += "\nID verificado de la referencia del mensaje actual: " + JsonSerializer.Serialize(resolvedProduct);
                }
                var attempt = await model.CallAsync(
                    [new ChatMessage(ChatRole.System, instructions), messages[^1]],
                    [], trace, provider, currentModel, false, token, CatalogSearchPlan.Format(catalogSearch.Declaration.JsonSchema));
                currentModel = attempt.Model;
                if (attempt.Response is null)
                {
                    return Finish(attempt.StopReason);
                }

                var plan = CatalogSearchPlan.VerifyIsolatedBound(userText, hasScreenSize) ??
                    ToolArguments.ReadJson<CatalogSearchPlan>(attempt.Response.Text);
                if (plan?.Action == "categories" && !explicitAdd && catalogSearch is SearchProductsTool categorySearch)
                {
                    return await ShowCategoriesAsync(categorySearch);
                }

                if (plan?.Action == "help" && !explicitAdd)
                {
                    return FinishHelp();
                }

                if (plan?.Action == "compare" && !explicitAdd)
                {
                    return await CompareAsync(plan.ComparisonTargets ?? []);
                }

                if (!explicitAdd && attributes is not null && plan?.Filters is { } selectionFilters &&
                    (plan.Action == "compare_options" ||
                     (previousComparison is not null && explicitComparison && plan.Action is "search" or "refine")))
                {
                    plan.DiscardDefaultPriceBounds(userText);
                    return await CompareOptionsAsync(attributes, selectionFilters);
                }

                if (plan?.Action is "stock" or "add" && resolvedProduct is { } id &&
                    string.Equals(plan.ProductId, id, StringComparison.OrdinalIgnoreCase) &&
                    _tools.ContainsKey(GetProductDetailsTool.Name) &&
                    (explicitAdd ? plan.Action == "add" && plan.Quantity is >= 1 and <= 10 &&
                        _tools.ContainsKey(AddToCartTool.Name) : plan.Action == "stock"))
                {
                    var args = new Dictionary<string, object?> { ["productId"] = id };
                    var details = await ExecuteToolAsync(GetProductDetailsTool.Name, args);
                    var product = details.Products.FirstOrDefault(item => item.ProductId == id);
                    if (product is null)
                    {
                        return Finish(AgentStop.FinalAnswer,
                            new AgentOutput("No encontré ese producto en el catálogo activo. ¿Podés revisar el código?", [], null, null), true);
                    }

                    if (plan.Action == "stock")
                    {
                        var stock = product.Availability.AvailableQty;
                        var message = stock == 0 ? "Este producto está agotado."
                            : stock == 1 ? "Hay 1 unidad disponible."
                            : $"Hay {stock} unidades disponibles.";
                        return Finish(AgentStop.FinalAnswer, new AgentOutput(message, [id], null, null), true);
                    }

                    return FinishCart(await cartTools.AddAsync(id, plan.Quantity!.Value));
                }

                if (!explicitAdd && plan?.Action is "cart" or "checkout" &&
                    _tools.ContainsKey(GetCartTool.Name))
                {
                    return FinishCart(await cartTools.SummaryAsync(plan.Action));
                }

                if (plan?.Action == "clarify_unit")
                {
                    return Finish(AgentStop.FinalAnswer, new AgentOutput(
                        "Necesito la unidad para aplicar ese límite.", [],
                        "¿Te referís a pulgadas de pantalla o a un precio en USD?", null), true);
                }

                if (plan is { Action: "search" or "refine", Filters: { } filters })
                {
                    plan.DiscardDefaultPriceBounds(userText);
                    plan.PreserveExplicitLaptopScreenSize(userText);
                    var hasCategory = filters.TryGetValue("category", out var category) &&
                        category is JsonElement { ValueKind: JsonValueKind.String } categoryValue &&
                        !string.IsNullOrWhiteSpace(categoryValue.GetString());
                    var refine = !hasCategory && (plan.Action == "refine" || (previousSearch is not null && filters.Count > 0 &&
                        filters.Keys.All(key => key is "minPrice" or "maxPrice" or "sort" or "limit" or "inStockOnly")));
                    if (!refine)
                    {
                        plan.PreserveExplicitBudget(userText);
                    }
                    if (refine && previousSearch is null)
                    {
                        return Finish(AgentStop.FinalAnswer, new AgentOutput(
                            "¿Qué tipo de producto querés buscar con esos filtros?", [], null, null), true);
                    }

                    var started = Stopwatch.GetTimestamp();
                    var result = await catalogSearch.ExecuteAsync(refine ? previousSearch!.Refine(filters) : filters,
                        new ToolContext(sessionId, userText, products, false, provider), token);
                    trace.Record("tool", SearchProductsTool.Name, result.Summary, result.TraceArgs,
                        AgentTrace.ElapsedSince(started), result.Error);
                    if (result.Error is null)
                    {
                        foreach (var product in result.Products)
                        {
                            products.Add(product.ProductId, product);
                        }

                        var message = result.Products.Count == 0
                            ? "No encontré productos con esos filtros. Podés cambiar el presupuesto o alguna característica para ver otras opciones."
                            : refine ? "Apliqué los cambios a la búsqueda anterior. Estas son las opciones que coinciden."
                            : recommendation is not null ? "Encontré estas opciones para sumar a tu carrito. Elegí la que querés agregar."
                            : "Encontré estos productos que coinciden con tu búsqueda.";
                        if (refine && previousSearch!.HasUsbCCharging() &&
                            result.TraceArgs is CatalogSearchMemory applied && applied.HasUsbCCharging())
                        {
                            message += " Mantuve el filtro de carga por USB-C.";
                        }
                        return Finish(AgentStop.FinalAnswer, new AgentOutput(message,
                            result.Products.Select(product => product.ProductId).ToList(), null, null), true);
                    }

                    if (result.Error == SearchProductsTool.UnknownBrand)
                    {
                        return Finish(AgentStop.FinalAnswer,
                            new AgentOutput("La marca solicitada no figura en el catálogo. ¿Querés ver opciones de otras marcas?", [], null, null), true);
                    }
                }
                else if (plan?.Action != "agent")
                {
                    RecordGuardrail("invalid_search_plan");
                }
            }

            while (trace.ModelCalls < settings.Value.MaxSteps)
            {
                var attempt = await model.CallAsync(messages, declarations, trace, provider, currentModel, corrected, token);
                currentModel = attempt.Model;
                if (attempt.Response is not { } response)
                {
                    return Finish(attempt.StopReason);
                }

                messages.AddRange(response.Messages);
                var calls = response.Messages.SelectMany(message => message.Contents.OfType<FunctionCallContent>()).ToArray();
                var final = calls is [{ Name: AgentOutput.Name } structured] ? structured : null;
                if (attempt.JsonReply || final is not null)
                {
                    var output = attempt.JsonReply
                        ? ToolArguments.ReadJson<AgentOutput>(response.Text)
                        : ToolArguments.Read<AgentOutput>(final!.Arguments);
                    if (output?.IsGrounded(products, prices, comparison) == true)
                    {
                        return Finish(AgentStop.FinalAnswer, output, true);
                    }

                    RecordGuardrail("invalid_output", output?.HasValidShape == true ? "ungrounded" : "invalid_schema");
                    if (corrected || trace.ModelCalls >= settings.Value.MaxSteps)
                    {
                        return Finish(AgentStop.InvalidOutput, output);
                    }

                    corrected = true;
                    if (final is not null)
                    {
                        ReturnToolResult(final, new
                        {
                            error = "Respond again. Set productIds to verified IDs or an empty array. Omit all monetary amounts, including the user's budget, and any unsupported claims.",
                        });
                    }
                    continue;
                }

                if (calls.Length == 0)
                {
                    RecordGuardrail("missing_structured_output");
                    if (corrected)
                    {
                        return Finish(AgentStop.InvalidOutput);
                    }

                    corrected = true;
                    messages.Add(new ChatMessage(ChatRole.User,
                        "Use the respond function for the final answer. Set productIds to verified IDs or an empty array."));
                    continue;
                }

                if (trace.ModelCalls >= settings.Value.MaxSteps)
                {
                    return Finish(AgentStop.MaxSteps);
                }

                if (corrected)
                {
                    RecordGuardrail("missing_structured_output");
                    return Finish(AgentStop.InvalidOutput);
                }

                foreach (var call in calls)
                {
                    var signature = call.Name + ":" + Canonical(JsonSerializer.SerializeToElement(call.Arguments));
                    if (signature == previousCall)
                    {
                        trace.Record("tool", _tools.ContainsKey(call.Name) ? call.Name : null, error: "repeated_tool_call");
                        return Finish(AgentStop.RepeatedTool);
                    }

                    previousCall = signature;
                    ToolResult result;
                    if (_tools.ContainsKey(call.Name))
                    {
                        result = await DispatchFunctionAsync(call);
                    }
                    else
                    {
                        result = ToolResult.Rejected("Use a declared tool. Call respond on its own at the end of the turn.");
                        trace.Record("tool", summary: result.Summary, error: result.Error);
                    }

                    comparison = result.Comparison ?? comparison;
                    changedCart = result.Cart ?? changedCart;
                    viewedCart = result.CartView ?? viewedCart;
                    if ((result.CartView ?? result.Cart) is { } cart)
                    {
                        prices.Add(cart.Subtotal);
                        foreach (var line in cart.Lines)
                        {
                            prices.Add(line.UnitPrice);
                            prices.Add(line.LineTotal);
                        }
                    }
                    ReturnToolResult(call, result.Payload);
                }
            }

            return Finish(AgentStop.MaxSteps);
        }
        catch (OperationCanceledException) when (timeout.IsCancellationRequested)
        {
            return Finish(AgentStop.Timeout);
        }
        catch (Exception exception)
        {
            trace.Record("guardrail", error: "turn_error");
            logger.LogWarning("Agent run {RunId} failed: {FailureType}", trace.RunId, exception.GetType().Name);
            return Finish(AgentStop.Error);
        }

        void ReturnToolResult(FunctionCallContent call, object value) =>
            messages.Add(new ChatMessage(ChatRole.Tool,
                [new FunctionResultContent(call.CallId, JsonSerializer.SerializeToElement(value, JsonSerializerOptions.Web))]));

        void RecordGuardrail(string reason, string? detail = null)
        {
            trace.Record("guardrail", summary: detail, error: reason);
            logger.LogWarning("Agent run {RunId} rejected output from {Provider}/{Model}: {Reason} ({Detail})",
                trace.RunId, provider, currentModel, reason, detail);
        }

        AgentTurn FinishCart(CartToolOutcome outcome)
        {
            pendingAddQuantity = outcome.PendingAddQuantity;
            viewedCart = outcome.Snapshot ?? viewedCart;
            changedCart = outcome.Updated ?? changedCart;
            foreach (var product in outcome.Candidates ?? [])
            {
                products[product.ProductId] = product;
            }

            return outcome.Output is { } output ? Finish(AgentStop.FinalAnswer, output, true) : Finish(AgentStop.Error);
        }

        async Task<AgentTurn> CompareOptionsAsync(CatalogAttributeContext attributes, Dictionary<string, object?>? changes = null)
        {
            var inSameCategory = string.Equals(previousComparison?.Category, attributes.Name, StringComparison.OrdinalIgnoreCase);
            var previousFilters = inSameCategory ? previousComparison?.Filters : null;
            var arguments = changes ?? new Dictionary<string, object?>();
            arguments["category"] = attributes.CategoryId;
            if (previousFilters is not null)
            {
                arguments = previousFilters.Refine(arguments);
            }

            var result = await ExecuteToolAsync(SearchProductsTool.Name, arguments);
            var ids = result.Products.Select(product => product.ProductId).ToArray();
            pendingComparison = new ComparisonMemory(attributes.Name, inSameCategory ? previousComparison?.ProductId : null,
                result.Error is null ? ids : inSameCategory ? previousComparison?.Options : null,
                result.Error is null ? result.TraceArgs as CatalogSearchMemory : previousFilters);
            var message = result.Error is not null ? "No pude aplicar ese filtro.\n\n" + attributes.Describe()
                : ids.Length == 0 ? $"No encontré {attributes.Label} con esos filtros.\n\n{attributes.Describe()}"
                : changes is null ? attributes.Describe() : $"Estos son los {attributes.Label} que coinciden con tus filtros.";
            var question = ids.Length > 0 ? attributes.Name == "Laptops"
                    ? "¿Qué laptop querés comparar y con cuál otra? Podés elegir por posición o indicar otra característica."
                    : "¿Cuáles querés comparar? Podés elegir por posición o indicar otra característica."
                : "¿Qué característica querés usar para elegir los modelos?";
            return Finish(AgentStop.FinalAnswer, new AgentOutput(message, [.. ids], question, null), true);
        }

        async Task<ToolResult?> FindCatalogMatchesAsync(string name, IReadOnlyList<string>? candidateIds = null)
        {
            if (!_tools.TryGetValue(SearchProductsTool.Name, out var lookup) || lookup is not SearchProductsTool search)
            {
                return null;
            }

            var started = Stopwatch.GetTimestamp();
            var result = await search.FindNameMatchesAsync(name, token, candidateIds);
            trace.Record("tool", SearchProductsTool.Name, result.Summary, latencyMs: AgentTrace.ElapsedSince(started));
            return result;
        }

        async Task<ComparisonSlot> ResolveComparisonTargetAsync(string target, string[]? options, ToolResult? knownMatch = null)
        {
            if (string.IsNullOrWhiteSpace(target) || target.Length > 120)
            {
                return new ComparisonSlot("", []);
            }

            var mentioned = userText.Contains(target, StringComparison.OrdinalIgnoreCase);
            var firstTwo = ComparisonMemory.SelectsFirstTwo(userText) && options?.Take(2).Contains(target) == true;
            if (CatalogSearchPlan.ResolveProduct(target, options) is { } id && (mentioned || firstTwo))
            {
                return new ComparisonSlot(id, [id]);
            }

            var name = ShoppingRequest.ProductName(target);
            var result = mentioned && name.Length > 0 ? knownMatch ?? await FindCatalogMatchesAsync(name) : null;
            return new ComparisonSlot(result?.Products.FirstOrDefault()?.Name ?? target,
                result?.Products.Select(product => product.ProductId).ToArray() ?? []);
        }

        async Task<AgentTurn> CompareAsync(string[] targets, ToolResult? knownMatch = null)
        {
            var options = previousComparison?.Options ?? latestProducts?.ToArray();
            var slots = new List<ComparisonSlot>();
            foreach (var target in targets.Where(target => !string.IsNullOrWhiteSpace(target)).Take(4))
            {
                slots.Add(await ResolveComparisonTargetAsync(target, options, knownMatch));
            }

            if (slots is [var selected] && previousComparison?.Slots is { } draft)
            {
                slots = [.. draft];
                var index = slots.FindIndex(slot => slot.ProductIds.Length != 1);
                if (index >= 0)
                {
                    var current = slots[index];
                    if (current.ProductIds.Length == 0)
                    {
                        slots[index] = selected;
                    }
                    else if (selected.ProductIds.Intersect(current.ProductIds).ToArray() is { Length: > 0 } narrowed)
                    {
                        slots[index] = current with { ProductIds = narrowed };
                    }
                }
            }
            else if (slots.Count < 2 && previousComparison?.ProductId is { } first &&
                !slots.Any(slot => slot.ProductIds is [var id] && id == first))
            {
                slots.Insert(0, new ComparisonSlot(first, [first]));
            }

            return await FinishComparisonAsync(slots, options);
        }

        async Task<AgentTurn> FinishComparisonAsync(List<ComparisonSlot> slots, string[]? options)
        {
            var category = ComparisonMemory.IsLaptopRequest(userText) ? "Laptops" : previousComparison?.Category;
            if (slots.FirstOrDefault(slot => slot.ProductIds.Length != 1) is { } unresolved &&
                _tools.TryGetValue(SearchProductsTool.Name, out var searchTool) && searchTool is SearchProductsTool search)
            {
                var allIds = slots.SelectMany(slot => slot.ProductIds).Distinct().ToArray();
                var verified = await search.ReadProductsAsync(allIds, token);
                foreach (var product in verified)
                {
                    products[product.ProductId] = product;
                }

                var candidates = unresolved.ProductIds.Where(products.ContainsKey).ToArray();
                var kept = slots.Where(slot => slot.ProductIds.Length == 1 && products.ContainsKey(slot.ProductIds[0]))
                    .Select(slot => products[slot.ProductIds[0]].Name).Distinct().ToArray();
                var clarification = candidates.Length > 1 ? $"Encontré varias versiones de {unresolved.Label}."
                    : "Me falta identificar uno de los modelos.";
                if (kept.Length > 0)
                {
                    clarification += $" Ya tengo {string.Join(", ", kept)} para la comparación.";
                }

                if (candidates.Length > 1)
                {
                    clarification += "\n" + string.Join('\n', candidates.Select((id, index) => $"{index + 1}. SKU {products[id].Sku}"));
                }

                pendingComparison = new ComparisonMemory(category, kept.Length == 1
                    ? slots.First(slot => slot.ProductIds.Length == 1 && products.ContainsKey(slot.ProductIds[0])).ProductIds[0]
                    : null, candidates, previousComparison?.Filters, [.. slots]);
                return Finish(AgentStop.FinalAnswer, new AgentOutput(clarification, [.. candidates],
                    candidates.Length > 1 ? "¿Qué variante querés comparar? Indicame su posición o el SKU."
                    : "¿Cuál es el nombre completo o el código del modelo que falta?", null), true);
            }

            var idsToCompare = slots.SelectMany(slot => slot.ProductIds).Distinct().ToList();
            if (idsToCompare.Count >= 2 && _tools.ContainsKey(CompareProductsTool.Name))
            {
                var result = await ExecuteToolAsync(CompareProductsTool.Name,
                    new Dictionary<string, object?> { ["productIds"] = idsToCompare });
                comparison = result.Comparison;
                if (comparison is not null)
                {
                    return Finish(AgentStop.FinalAnswer, new AgentOutput(
                        "Acá tenés la comparación con los datos actuales del catálogo.", idsToCompare, null, true), true);
                }
            }
            else if (idsToCompare.Count == 1 && _tools.ContainsKey(GetProductDetailsTool.Name))
            {
                var id = idsToCompare[0];
                var detail = await ExecuteToolAsync(GetProductDetailsTool.Name, new Dictionary<string, object?> { ["productId"] = id });
                if (detail.Products.FirstOrDefault(product => product.ProductId == id) is { } selected)
                {
                    pendingComparison = new ComparisonMemory(category, id, options, previousComparison?.Filters);
                    return Finish(AgentStop.FinalAnswer, new AgentOutput($"Seleccionaste {selected.Name}.",
                        [id], "¿Con qué otro modelo querés compararlo?", null), true);
                }
            }

            pendingComparison = new ComparisonMemory(category, null, options, previousComparison?.Filters);
            var question = category == "Laptops" ? "¿Qué laptop querés comparar y con cuál otra?"
                : "¿Qué modelo querés comparar y con cuál otro?";
            var message = slots.Count == 0 ? "Puedo comparar precio, stock y especificaciones."
                : "Necesito identificar modelos activos del catálogo. Podés indicarme sus nombres, códigos o posiciones.";
            return Finish(AgentStop.FinalAnswer, new AgentOutput(message, [], question, null), true);
        }

        async Task<AgentTurn> ShowCategoriesAsync(SearchProductsTool catalog)
        {
            var started = Stopwatch.GetTimestamp();
            var categories = await catalog.GetCategoriesAsync(token);
            trace.Record("tool", SearchProductsTool.Name, $"{categories.Count} catalog categories",
                latencyMs: AgentTrace.ElapsedSince(started));
            pendingComparison = previousComparison;
            if (categories.Count == 0)
            {
                return Finish(AgentStop.FinalAnswer, new AgentOutput(
                    "Todavía no hay categorías registradas en el catálogo.", [], null, null), true);
            }

            var labels = categories.Select(category =>
            {
                var label = CatalogAttributeContext.CategoryLabel(category.Name);
                return label.Equals(category.Name, StringComparison.OrdinalIgnoreCase)
                    ? $"• {category.Name}" : $"• {char.ToUpperInvariant(label[0])}{label[1..]} ({category.Name})";
            });
            return Finish(AgentStop.FinalAnswer, new AgentOutput(
                $"Estas son las categorías del catálogo:\n{string.Join('\n', labels)}",
                [], "¿Cuál querés explorar?", null), true);
        }

        AgentTurn FinishHelp() => Finish(AgentStop.FinalAnswer,
            new AgentOutput(ShoppingRequest.HelpMessage, [], null, null), true);

        Task<ToolResult> DispatchFunctionAsync(FunctionCallContent call, string? authorizedProductId = null) =>
            ExecuteToolAsync(call.Name, call.Arguments, authorizedProductId);

        async Task<ToolResult> ExecuteToolAsync(string name, IDictionary<string, object?>? arguments, string? authorizedProductId = null)
        {
            var started = Stopwatch.GetTimestamp();
            var result = await _tools[name].ExecuteAsync(arguments,
                new ToolContext(sessionId, userText, products, changedCart is not null, provider,
                    authorizedProductId ?? requestedProductId, lastAddedProductId, undoChange), token);
            trace.Record("tool", name, result.Summary, result.TraceArgs, AgentTrace.ElapsedSince(started), result.Error);
            foreach (var product in result.Products)
            {
                products[product.ProductId] = product;
                prices.Add(product.CurrentPrice);
            }

            return result;
        }

        AgentTurn Finish(string reason, AgentOutput? output = null, bool grounded = false)
        {
            var completed = reason == AgentStop.FinalAnswer;
            var selected = output?.SelectProducts(products) ?? [];
            var text = grounded ? output!.Message!.Trim()
                : reason == AgentStop.InvalidOutput
                    ? selected.Count > 0
                        ? "Te muestro los productos que pude verificar. Probá precisar tu consulta para obtener una recomendación."
                        : "No pude verificar una respuesta para esta consulta. Probá reformularla o usar el buscador del catálogo."
                    : DegradedMessage;
            if (changedCart is not null && !grounded)
            {
                text = $"El carrito se actualizó. {text}";
            }

            var table = grounded && output!.Comparison == true ? comparison : null;
            if (table is not null)
            {
                selected = selected.Concat(table.ProductIds.Select(id => products[id])).DistinctBy(product => product.ProductId).ToArray();
            }

            var verifiedCart = changedCart ?? viewedCart;
            var nextAction = verifiedCart is null ? null
                : (changedCart is not null || grounded && output!.NextAction == "checkout") &&
                  verifiedCart.ItemCount > 0 && verifiedCart.Lines.All(line => line.Issue is null) ? "checkout"
                : "cart";
            var reply = new AssistantReply(trace.RunId, text, selected,
                !completed, grounded ? output!.ClarificationQuestion : null, table, changedCart is not null, verifiedCart, nextAction);
            var status = completed ? "completed" : reason == AgentStop.Error ? "failed" : "degraded";
            var run = new AgentRunDto(trace.RunId, conversationId, provider, trace.LastModel ?? currentModel, status, reason,
                trace.InputTokens, trace.OutputTokens, trace.ElapsedMs, trace.Steps);
            logger.LogInformation("Agent run {RunId} used {Provider}/{Model} and finished {Status} with {StopReason}: {Steps} steps, {InputTokens} input and {OutputTokens} output tokens in {ElapsedMs} ms",
                run.RunId, run.Provider, run.Model, run.Status, run.StopReason, run.Steps.Count, run.InputTokens, run.OutputTokens, run.LatencyMs);
            return new AgentTurn(reply, run, pendingComparison, pendingBudget, pendingAddQuantity);
        }
    }

    private static string Canonical(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.Object => "{" + string.Join(",", value.EnumerateObject().OrderBy(property => property.Name, StringComparer.Ordinal)
            .Select(property => JsonSerializer.Serialize(property.Name) + ":" + Canonical(property.Value))) + "}",
        JsonValueKind.Array => "[" + string.Join(",", value.EnumerateArray().Select(Canonical)) + "]",
        JsonValueKind.Number when value.TryGetDecimal(out var number) => number.ToString("G29", CultureInfo.InvariantCulture),
        _ => value.GetRawText(),
    };
}
