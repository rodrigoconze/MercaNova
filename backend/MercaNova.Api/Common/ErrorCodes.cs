namespace MercaNova.Api.Common;

/// <summary>
/// Codes estables de ProblemDetails, tal como figuran en docs/openapi.yaml. Uno nuevo se agrega
/// primero en el contrato.
/// </summary>
public static class ErrorCodes
{
    public const string ValidationError = "VALIDATION_ERROR";
    public const string ConfirmationRequired = "CONFIRMATION_REQUIRED";
    public const string ProductNotFound = "PRODUCT_NOT_FOUND";
    public const string ProductInactive = "PRODUCT_INACTIVE";
    public const string InsufficientStock = "INSUFFICIENT_STOCK";
    public const string OutOfStock = "OUT_OF_STOCK";
    public const string CartEmpty = "CART_EMPTY";
    public const string CartItemNotFound = "CART_ITEM_NOT_FOUND";
    public const string PreviewNotFound = "PREVIEW_NOT_FOUND";
    public const string PreviewNotConfirmable = "PREVIEW_NOT_CONFIRMABLE";
    public const string OrderNotFound = "ORDER_NOT_FOUND";
    public const string PreviewExpired = "PREVIEW_EXPIRED";
    public const string PreviewUsed = "PREVIEW_USED";
    public const string CartChanged = "CART_CHANGED";
    public const string PriceChanged = "PRICE_CHANGED";
    public const string InsufficientStockAtWarehouse = "INSUFFICIENT_STOCK_AT_WAREHOUSE";
    public const string RateLimited = "RATE_LIMITED";
    public const string ConversationNotFound = "CONVERSATION_NOT_FOUND";
    public const string AgentRunNotFound = "AGENT_RUN_NOT_FOUND";
    public const string EmptyTranscription = "EMPTY_TRANSCRIPTION";
    public const string TranscriptionUnavailable = "TRANSCRIPTION_UNAVAILABLE";
    public const string AudioTooLarge = "AUDIO_TOO_LARGE";
    public const string UnsupportedAudioFormat = "UNSUPPORTED_AUDIO_FORMAT";
}
