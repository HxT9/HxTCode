namespace HxTCode.Connections;

// A server speaking the OpenAI chat API (/v1/models, /v1/chat/completions).
public interface IOpenAiConnection : IConnection
{
    // Base address, e.g. http://localhost:11434. "/v1" is added when missing.
    string Url { get; set; }
    string Model { get; set; }
    // Sent as "Authorization: Bearer <key>"; empty for servers that need none (Ollama, LM Studio...).
    string ApiKey { get; set; }
}
