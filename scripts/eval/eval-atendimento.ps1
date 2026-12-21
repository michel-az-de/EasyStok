# Eval da assistente de atendimento contra o modelo real (#3900).
#
# Roda os cenarios de EasyStock.Infra.Integrations.UnitTests/Ia/EvalAtendimento/Dados/cenarios, 3 vezes cada (pass^3),
# e reprova se o aceite da issue nao for atingido: 95% no geral e 100% em dinheiro, pedido, alergeno, terceiros e robo.
# Gasta API. O CI nao roda isto: sem EASYSTOK_TEST_EVAL_ATENDIMENTO=1 e sem chave o teste e pulado.
#
# Uso (PowerShell, na raiz do repositorio):
#   $env:Anthropic__ApiKey = '<chave>'
#   powershell -File scripts/eval/eval-atendimento.ps1
#   powershell -File scripts/eval/eval-atendimento.ps1 -Modelo claude-sonnet-5 -Filtro dinheiro -Paralelismo 4
#   powershell -File scripts/eval/eval-atendimento.ps1 -CenariosExtras C:\fora-do-repo\replay
#
# -Filtro: trecho do id do cenario ou nome exato da categoria.
# -CenariosExtras: pasta FORA do repositorio com conversas exportadas no mesmo formato (replay). Nao versione dado de cliente.
# Relatorio: TestResults/eval-atendimento/relatorio-<data>.md (pasta ignorada pelo git).
param(
    [string]$Modelo,
    [string]$Filtro,
    [string]$CenariosExtras,
    [int]$Paralelismo = 2
)

$ErrorActionPreference = 'Stop'

if ([string]::IsNullOrWhiteSpace($env:Anthropic__ApiKey)) {
    Write-Error 'Defina $env:Anthropic__ApiKey antes de rodar. A chave nao vai em arquivo nem em argumento.'
    exit 2
}

$raiz = Resolve-Path (Join-Path $PSScriptRoot '..\..')
$env:EASYSTOK_TEST_EVAL_ATENDIMENTO = '1'
$env:EVAL_ATENDIMENTO_PARALELISMO = "$Paralelismo"
if ($Modelo) { $env:Anthropic__ModeloAgente = $Modelo }
$env:EVAL_ATENDIMENTO_FILTRO = $Filtro
$env:EVAL_ATENDIMENTO_CENARIOS_EXTRAS = $CenariosExtras

try {
    dotnet test (Join-Path $raiz 'EasyStock.Infra.Integrations.UnitTests') `
        --filter 'Category=EvalModeloReal' `
        --logger 'console;verbosity=detailed'
    exit $LASTEXITCODE
}
finally {
    $env:EASYSTOK_TEST_EVAL_ATENDIMENTO = $null
    $env:EVAL_ATENDIMENTO_PARALELISMO = $null
    $env:EVAL_ATENDIMENTO_FILTRO = $null
    $env:EVAL_ATENDIMENTO_CENARIOS_EXTRAS = $null
}
