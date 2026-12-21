using EasyStock.Web.Models.Api;

namespace EasyStock.Web.Services;

public class InteligenciaService(ApiClient api, SessionService session) : TenantServiceBase(session)
{

    public Task<ApiResult<InteligenciaBoardApi>> BoardAsync(int periodo = 30) =>
        api.GetAsync<InteligenciaBoardApi>($"inteligencia/board?empresaId={GetEmpresaId()}&periodo={periodo}");

    public Task<ApiResult<List<EstoqueBaixoApi>>> EstoqueBaixoAsync(int pageSize = 10) =>
        api.GetAsync<List<EstoqueBaixoApi>>($"inteligencia/estoque-baixo?empresaId={GetEmpresaId()}&pageSize={pageSize}");

    public Task<ApiResult<List<ProximoVencimentoApi>>> ProximoVencimentoAsync(int dias = 30, int pageSize = 10) =>
        api.GetAsync<List<ProximoVencimentoApi>>($"inteligencia/proximo-vencimento?empresaId={GetEmpresaId()}&dias={dias}&pageSize={pageSize}");

    // O endpoint /parados liga o filtro em "diasSemMovimento" (não "dias"); enviar a
    // chave errada fazia o filtro ser silenciosamente ignorado (divergência de contrato).
    public Task<ApiResult<List<ItemParadoApi>>> ItensParadosAsync(int dias = 60, int pageSize = 10) =>
        api.GetAsync<List<ItemParadoApi>>($"inteligencia/parados?empresaId={GetEmpresaId()}&diasSemMovimento={dias}&pageSize={pageSize}");

    // Alimenta o painel de sugestão e a geração de lista de compras.
    public Task<ApiResult<List<SugestaoReposicaoApi>>> SugestaoReposicaoListaAsync(int pageSize = 50) =>
        api.GetAsync<List<SugestaoReposicaoApi>>($"inteligencia/sugestao-reposicao?empresaId={GetEmpresaId()}&pageSize={pageSize}");

    public Task<ApiResult<List<ProjecaoRupturaInteligenciaApi>>> ProjecaoRupturaAsync(int pageSize = 5) =>
        api.GetAsync<List<ProjecaoRupturaInteligenciaApi>>($"inteligencia/projecao-ruptura?empresaId={GetEmpresaId()}&pageSize={pageSize}");
}
