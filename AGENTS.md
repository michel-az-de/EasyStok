# AGENTS.md — EasyStok

**Plano vivo (D15):** atividade que edita arquivo, roda comando com efeito ou delega a agente começa com um plano em `~/.claude/planos/<sessão>.md`, que passa por banca, é relido a cada ação e vira o handoff. Regra completa na seção D15 de `ATLAS_AGENT_DISCIPLINE_V1`, projetada em `~/.claude/CLAUDE.md` e `~/.codex/AGENTS.md`.

Regras comuns a qualquer agente (Claude Code, Codex, Kimi, Copilot). Claude Code acrescenta o `CLAUDE.md`.

## Projeto

- Stack: .NET 10 (`global.json`), PostgreSQL, EF Core, Clean Architecture. Solução `EasyStok.sln`.
- Frentes: API `EasyStock.Api`, console React `EasyStock.Console/` (ADR-0054, destino dos módulos), PWA em `EasyStock.Api/wwwroot/pwa/` (backup offline, ADR-0059), API mobile em `EasyStock.Api/Mobile` (ADR-0019). `EasyStock.Web` (Razor) não recebe tela nova (ADR-0059).
- Produção: VPS `/opt/stacks/easystok`, publicada por `scripts/deploy/vps-deploy.sh` (só o Felipe ou sessão autorizada). Agente só usa `--urgente` no `vps-deploy.sh` e no `console-deploy.sh` com GO explícito do Felipe na sessão: a opção pula o portão de CI. Fly.io, Render e Azure estão desligados e seus arquivos saíram do repositório (#1890); o histórico fica no git.
- Multi-tenant é risco máximo: `EmpresaId` do JWT em toda leitura e escrita, filtro global + checagem no use case, 400 se divergir.

## Fonte da verdade

1. Estado atual vem de Git, `gh`, CI e serviços vivos. Documento é snapshot: `.knowledge/*.md` tem datas de maio a outubro de 2026; não use contagens, plataforma ou bloqueios de lá sem conferir.
2. Roteador técnico: `.knowledge/README.md`. Abra no máximo 1 ou 2 documentos da área. `audit-brutal.md` não se regenera.
3. Decisões: `docs/adr/` (fluxo em `0043`, tiers em `0055`). Planos: `docs/plan/README.md`. Pendências: issues e board do GitHub.
4. Não crie `.md` novo sem pedido. Atualize a fonte canônica que a mudança afetar.

## Fluxo (ADR-0043, PR-first)

issue -> branch `tipo/slug-N` -> commits -> push -> PR `closes #N` (`refs #N` se a issue tem aceite de pós-merge, ADR-0070) -> CI + review -> merge por tier -> limpeza.

| Regra | Conteúdo |
|---|---|
| Branch | Nada direto no `master`. Hotfix só com urgência real e GO explícito na sessão. |
| Stage | Arquivo por arquivo. Nunca `git add -A` ou `git add .`. |
| Commit | `tipo(escopo): descrição` imperativa em PT-BR, `refs #N`. Proibido wip, temp, checkpoint. |
| Gate | `powershell -File scripts/poka-yoke/gate.ps1` (build + arch-tests, ADR-0040) verde antes de cada commit; é o Husky pre-commit. |
| Artefatos | bin/, obj/, publish/, dist/, admin/, .claude/projects/, *.dll, *.exe, *.pdb nunca entram no commit. |
| Assinatura | Mudou assinatura pública: todos os call-sites no mesmo commit (`git grep` antes). |
| Worktree | Paralelo ou arriscado: `C:\rep\.worktrees\EasyStok\<slug>`, 1 worktree = 1 branch = 1 issue. WIP alheio não se descarta nem se reaproveita. |
| Limpeza | Worktrees vivem em `C:\rep\.worktrees\EasyStok\`, `.claude/worktrees/` (harness) e `~/.codex/worktrees/` (Codex). Integrada = limpa e PR `MERGED` com head local igual ao `headRefOid`; squash não é ancestral, então `branch -d` recusa e só nesse caso vale `-D`. PR fechada sem merge: remove o worktree e mantém a branch. Antes do `worktree remove`, `git config core.longpaths true`. |
| Inacabado | Fica na branch e na issue aberta. Stash não é memória. |
| Pronto | Só com PR `MERGEABLE` no instante do relatório, checks verdes e aceite marcado, salvo o de pós-merge (ADR-0070, item 6): só o que por natureza se mede depois do merge; o que dá para medir na PR barra, e a issue só fecha com a prova. CI verde não prova integração com o trunk atual. |
| Medir | Toda afirmação de estado exige comando antes (git, build, gh). Premissa refutada: pare e reporte. |
| Dúvida | Genuína e com consequência: uma pergunta, decisiva. Tarefa clara segue sem esperar. |

## Comunicação

PT-BR direto, sem floreio, sem travessão. Resposta = ação + resultado. Código, identificadores e commits seguem o padrão do repo.

**Grafia da marca:** escreva sempre "Casa da Baba" e "Baba", sem acento, em código, tela, teste, doc, commit, issue e PR. A grafia com acento é erro; o teste `GrafiaDaMarcaTests` barra a volta (#2517). Regra definitiva do Felipe, 13/11/2026.

<!-- BEGIN CASA-BABA-HUB -->
## Hub da Casa da Baba

Marca, operação, estudos e mapa dos sistemas: [contexto compartilhado](https://github.com/michel-az-de/casa-da-baba-conhecimento/blob/master/hub-projeto/CONTEXTO-COMPARTILHADO.md) e [repositórios vinculados](https://github.com/michel-az-de/casa-da-baba-conhecimento/blob/master/hub-projeto/REPOSITORIOS-VINCULADOS.md). Repo privado `michel-az-de/casa-da-baba-conhecimento`; clone local opcional em `../casa-da-baba-conhecimento/hub-projeto/`. É navegação: código, contratos, decisões e regras continuam neste repositório.
<!-- END CASA-BABA-HUB -->
