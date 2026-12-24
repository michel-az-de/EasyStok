namespace EasyStock.Application.Ports.Output.Ai;

/// <summary>
/// #4074: IA da sugestão de resposta e de nota. Com <c>AnthropicSugestao</c> configurada, é o cliente próprio
/// (Haiku); sem ela, o <see cref="IAgenteLlmClient"/> que a API já tem.
/// </summary>
public interface ISugestaoAtendimentoLlmClient : IAgenteLlmClient;
