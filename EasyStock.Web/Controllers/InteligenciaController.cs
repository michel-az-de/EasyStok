using EasyStock.Web.Models.ViewModels.Inteligencia;
using EasyStock.Web.Services;
using Microsoft.AspNetCore.Mvc;

namespace EasyStock.Web.Controllers;

public class InteligenciaController(InteligenciaService svc, SessionService session) : BaseController(session)
{
    [HttpGet("/inteligencia")]
    public async Task<IActionResult> Index()
    {
        ViewBag.Title = "Inteligência Operacional";
        ViewBag.ActiveMenuItem = "Inteligencia";

        var vm = new InteligenciaViewModel();

        var boardTask     = svc.BoardAsync();
        var baixoTask     = svc.EstoqueBaixoAsync();
        var vencTask      = svc.ProximoVencimentoAsync();
        var paradoTask    = svc.ItensParadosAsync();
        var reposTask     = svc.SugestaoReposicaoListaAsync(10);
        var rupturaTask   = svc.ProjecaoRupturaAsync();

        await Task.WhenAll(boardTask, baixoTask, vencTask, paradoTask, reposTask, rupturaTask);

        var boardResult   = await boardTask;
        var baixoResult   = await baixoTask;
        var vencResult    = await vencTask;
        var paradoResult  = await paradoTask;
        var reposResult   = await reposTask;
        var rupturaResult = await rupturaTask;

        if (boardResult.HttpStatus == StatusCodes.Status403Forbidden)
        {
            vm.SemPermissao = boardResult.ErrorMessage ?? "Você não tem acesso aos relatórios.";
            return View(vm);
        }

        if (boardResult.Success && boardResult.Data is { } board)
        {
            vm.QuantidadeEmEstoque    = board.QuantidadeEmEstoque;
            vm.ValorTotalEstoque      = board.ValorTotalEstoque;
            vm.MediaVendasDiaria      = board.MediaVendasDiaria;
            vm.ProjecaoReceitaPeriodo = board.ProjecaoReceitaPeriodo;
        }
        else
        {
            vm.BoardLoadFailed = true;
        }

        vm.EstoqueBaixo       = baixoResult.Success   ? baixoResult.Data   : null;
        vm.ProximoVencimento  = vencResult.Success    ? vencResult.Data    : null;
        vm.ItensParados       = paradoResult.Success  ? paradoResult.Data  : null;
        vm.SugestoesReposicao = reposResult.Success   ? reposResult.Data   : null;
        vm.ProjecaoRuptura    = rupturaResult.Success ? rupturaResult.Data : null;

        return View(vm);
    }
}
