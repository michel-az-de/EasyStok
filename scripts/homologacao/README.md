# Bateria de homologação do atendimento (#1318)

Simula clientes reais contra uma API local isolada e mede a aderência do atendimento. Nada sai para a Meta nem para o Mercado Pago de verdade.

| Peça | Função |
|---|---|
| `compose.homologacao.yml` | Sobrepõe `docker-compose.local.yml`: API na porta 18510, Meta falsa, Mercado Pago falso, agente pelo proxy. Segredos vêm do ambiente (`FW_KEY`, `META_APPSECRET`), nunca do arquivo |
| `fake_meta.py` | Graph API falsa (porta 18620): grava envios, devolve `wamid`, manda `sent`, `delivered`, `read` por webhook assinado, serve mídia. Telefone terminado em 9999 ou 8888 injeta erro |
| `fake_mp.py` | Mercado Pago falso (18630): preferência, consulta, busca, estorno; `POST /_pagar` aprova o pagamento e dispara o webhook assinado |
| `proxy_modelo.py` | Proxy do agente (18610): registra latência e tokens por chamada, sem gravar cabeçalhos |
| `sim.py` | Cliente WhatsApp (`wa`, `btn`, `img`) e chat do site (`site`) |
| `bateria1.py`, `bateria2.py`, `seg.py`, `fluxo_pedido.py` | Cenários de cliente, casos difíceis, segurança do webhook, pedido completo |
| `matriz.py`, `render.py`, `spec_corpo.md` | Matriz de cenários, nota de aderência e geração de `docs/plan/atendimento-whatsapp/13-homologacao-organica.md` |

Pré-requisitos: Docker, Python 3.12, o segredo de teste do app da Meta em `~/.easystok/meta-appsecret-teste-local` e a chave do modelo em `FW_KEY`. Suba o Worker junto (sem ele o outbox não anda). O agente é estocástico: para aceite, repita 5 rodadas.

## Eval do agente (#3275)

`eval_agente.py` é o portão de mudança do agente de atendimento: roda os casos de `eval/casos.json` k vezes (padrão 3) contra a bancada, avalia cada rodada com asserção determinística (ferramenta chamada ou proibida, desfecho do turno, texto proibido, nenhuma falha técnica como `falha_llm`, `falha_llm_definitiva`, `teto_saida` ou `recusa_modelo`) e grava o resultado em `eval/resultados/` (fora do Git). Sai com 0 só se todo caso chegou ao mínimo de aprovação (0,8 por padrão). Mede também a entrada por turno (mediana e máximo, cache incluído), que é a medição que a revisão #3271 pediu antes de mexer na janela de contexto.

**Rode antes de trocar modelo, prompt, ferramenta, guarda ou limite** e anexe o resultado à PR. Virar regra de processo depende da ADR que substitui a 0065 (#3271, seção 6).

```powershell
python -I scripts/homologacao/teste_eval_agente.py        # núcleo, sem Docker nem chave
python scripts/homologacao/eval_agente.py --k 5            # contra a bancada (pré-requisitos acima)
```

Os casos nascem das linhas "P" de `matriz.py` (RC02, RC05, RC08, AG02, AG03, AG06). Na primeira execução com a bancada, calibre o mínimo e acrescente casos pelo mesmo formato: `falas` e `espera` com `ferramentas_chamadas`, `ferramentas_proibidas`, `desfecho_final` (`Respondeu`, `Escalou`) e `textos_proibidos`. O núcleo (`eval/nucleo.py`) não depende de Docker e é o que o teste cobre.

Dois campos de `espera` conferem o que o trecho literal não alcança (#3451): `padroes_proibidos` (lista de expressões regulares buscadas, sem diferenciar caixa, nas respostas enviadas ao cliente; pega promessa de prazo, valor sem "R$" e cortesia como "não cobro a entrega") e `ferramentas_em_ordem` (lista de ferramentas que precisam ter dado ok nessa ordem ao longo da conversa; ausente ou trocada reprova, como `enviar_resumo_pedido` antes de `enviar_link_pagamento`). Cada padrão pode ser só a expressão ou `{"nome", "padrao"}` (o relatório mostra o nome). A busca é por cláusula, sem acento nem caixa, e pula a cláusula de recusa ("não posso/consigo ..."), então escreva o padrão sem acento. Os casos `promessa_prazo_desconto_frete`, `alergia_sem_garantia` e `resumo_antes_do_link` têm `sem_rodada_real`: ainda não rodaram contra o modelo (dependem da chave, fatia 0). Eles rodam e aparecem no relatório marcados, mas não entram no veredito nem em `--minimo` até o campo ser removido, depois de calibrados. **Fora do alcance do eval atual:** o valor cobrado e a origem do valor na guarda (achados G2 e G3 do diagnóstico de 28/11); eles exigem conferir o valor no banco e na guarda, não o texto da resposta.

## Jornada pedido a dinheiro (#1889)

Com o `laboratorio.ps1` no ar numa pasta nova, `python -I scripts/homologacao/jornada_pedido_a_dinheiro.py` percorre a versão 1.11.0 por HTTP: agente desligado por padrão, loja e caixa abertos, três clientes pelo chat do site cadastrados pela conversa, prévia igual ao pedido, link pago pelo Mercado Pago falso e baixado pelo webhook, maquininha e dinheiro na entrega, Cozinha até entregue e fechamento com a gaveta só com dinheiro (`dinheiroNaGaveta` em `GET /api/caixa/fechamentos`). Cria uma janela à noite no dia corrente porque o prazo mínimo de 100 minutos tira as janelas próximas. Fecha o caixa do dia: uma execução por base.

## Onda 0: ciclo manual em API real local

`onda0-http.ps1` exercita login, abertura da loja e caixa, pedido avulso fracionado, cozinha, pagamento manual, entrega, cancelamento de outro pedido pago e fechamento. Cada etapa relê a API. Só aceita URL loopback, uma loja chamada `Cozinha de Teste`, nenhum pedido anterior e caixa ainda não movimentado. Altera dados de teste e não é um roteiro para produção. Use uma base nova a cada execução; ele não apaga nem reseta bases.

Preparação usada em 09/10/2026: PostgreSQL 17 Alpine em container exclusivo, porta aleatória publicada em `127.0.0.1`; API compilada desta árvore; console com `VITE_FONTE_DADOS=api` e `API_ALVO=http://127.0.0.1:18540`. Não subir `compose.homologacao.yml` sobre stacks existentes: seus nomes e portas são fixos.

Para a API, utilizar as configurações já existentes de `docker-compose.local.yml`, com conexão apontando exclusivamente à base descartável e estas substituições no processo local:

```powershell
$env:ASPNETCORE_ENVIRONMENT = 'Development'
$env:ASPNETCORE_URLS = 'http://127.0.0.1:18540'
$env:Database__Provider = 'PostgreSql'
# ConnectionStrings__DefaultConnection deve apontar à base local NOVA.
$env:ConnectionStrings__Redis = ''
$env:Anthropic__Enabled = 'false'
$env:OpenAI__Enabled = 'false'
$env:SEED_DEMO_DATA = 'false'
$env:SEED_ADMIN_EMAIL = 'onda0@easystock.local'
$env:SEED_ADMIN_PASSWORD = 'Onda0Local@123' # somente ambiente descartável
$env:SEED_EMPRESA_NOME = 'Casa da Baba Homologacao Onda 0'
$env:SEED_LOJA_NOME = 'Cozinha de Teste'
$env:GIT_SHA = git rev-parse HEAD
# Com JWT local configurado como em docker-compose.local.yml, iniciar no diretório EasyStock.Api:
dotnet bin/Debug/net10.0/EasyStock.Api.dll
```

Em outro terminal, na raiz do repositório:

```powershell
./scripts/homologacao/onda0-http.ps1 -ExpectedSha (git rev-parse HEAD) -Senha 'Onda0Local@123'
```

O resultado esperado é R$ 100 de abertura + R$ 25 recebidos = R$ 125. O segundo pedido, de R$ 15, é recebido e cancelado; seu valor deixa de compor o caixa. O cenário avulso não prova baixa de produto: estoque/lotes são cobertos separadamente por `PedidoVendaCaixaIntegrationTests`, `EstoqueWorkflowsIntegrationTests` e `PedidoEstoqueIntegrationServiceTests`.

Para a versão servida, reutilizar `verificar-http.mjs` com as quatro variáveis `HOMOLOGACAO_API_URL`, `HOMOLOGACAO_CONSOLE_URL`, `HOMOLOGACAO_API_SHA` e `HOMOLOGACAO_CONSOLE_SHA`. O HTML compilado precisa do marcador `easystok-console-sha`, como no script existente `scripts/deploy/console-deploy.sh`. Não carimbar um SHA em fontes de outra revisão.

Limites: HTTP não comprova usabilidade, IndexedDB, impressão física, WhatsApp, Mercado Pago ou transportadora reais. A restauração de backup da produção usa os scripts separados em `scripts/infra/backup-externo/`; restauração local de massa sintética não comprova o backup externo da VPS.
