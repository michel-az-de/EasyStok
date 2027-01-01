#!/usr/bin/env bash
# =============================================================================
# console-deploy.sh - publica o console do operador em https://app.easystok.online
# (HTML estatico servido pelo Caddy, que repassa /api para o ez-api). Issue #1358.
#
# Sempre publica o origin/master: monta a partir de `git archive` (arvore limpa,
# nunca de worktree parada), no modo API (VITE_FONTE_DADOS=api, VITE_API_BASE
# vazio = mesma origem), carimba <meta name="easystok-console-sha"> com o SHA,
# guarda backup do index.html no servidor, copia e confere o SHA servido.
# Avisa quando a API em producao esta noutro SHA (12-go-live.md, passo 4).
#
# Em 2026-10-02 o console no ar era de 01/10 23:06 UTC enquanto a API estava no
# master; a copia manual escondia a discrepancia.
#
# Portao de CI (#4181, regra em portao-ci.sh): antes de montar, o commit precisa de CI,
# CI docs, build-images, secret-scan e console verdes no master. Em andamento: espera ate
# ESPERA_CI. Vermelho, cancelado, ausente, GitHub sem resposta ou prazo esgotado: sai 10.
# Emergencia: --urgente --motivo pula o portao e pede confirmacao; sem o GitHub nao ha
# publicacao nem assim, porque o codigo sai do origin/master. Tambem recusa rodar a partir
# de uma copia diferente da do origin/master (worktree antigo). Cada publicacao, certa,
# falha ou interrompida, grava uma linha no deploy-history.log do servidor: data, modo
# (console ou console-urgente), sha, rc, quem e motivo.
#
# Uso:
#   scripts/deploy/console-deploy.sh              # monta e publica o origin/master
#   scripts/deploy/console-deploy.sh --so-montar  # so monta e confere, sem portao nem SSH
#   scripts/deploy/console-deploy.sh --urgente --motivo "<por que>"
#                                                 # emergencia: pula o portao de CI; pede
#                                                 # para digitar o sha (ou URGENTE_CONFIRMA=<sha8>)
#
# Saidas: 0 publicado e conferido | 1 falha | 2 uso ou SHA esperado invalido | 3 outro deploy em
# andamento, do Console ou da API | 7 SHA divergente, copia antiga do script ou master que andou
# antes da troca | 8 --urgente sem confirmacao | 9 SHA servido diferente do publicado
# | 10 recusado pelo portao de CI.
#
# Variaveis: VPS_HOST (hostinger), DESTINO (/opt/stacks/shared/docs/easystok-console),
# URL_CONSOLE (https://app.easystok.online), URL_VERSAO_API (https://api.easystok.online/health/version),
# CONSOLE_SHA_ESPERADO (opcional, SHA completo revisado; recusa outro master antes de publicar)
# e as do portao: ESPERA_CI (3600 s; 0 nao espera) e ESPERA_CI_PASSO (20 s).
# =============================================================================
set -euo pipefail
. "$(dirname "$0")/portao-ci.sh"

VPS_HOST="${VPS_HOST:-hostinger}"
DESTINO="${DESTINO:-/opt/stacks/shared/docs/easystok-console}"
URL_CONSOLE="${URL_CONSOLE:-https://app.easystok.online}"
URL_VERSAO_API="${URL_VERSAO_API:-https://api.easystok.online/health/version}"
SO_MONTAR=0 URGENTE=0 MOTIVO=""
while [ $# -gt 0 ]; do
  case "$1" in
    --so-montar) SO_MONTAR=1 ;;
    --urgente) URGENTE=1 ;;
    --motivo) [[ "${2:-}" =~ [^[:space:]] ]] || uso "--motivo exige um texto"; MOTIVO="$(coluna "$2")"; shift ;;
    *) uso "opcao desconhecida: $1" ;;
  esac
  shift
done
[ "$URGENTE" = 0 ] || [ -n "$MOTIVO" ] || uso "--urgente exige --motivo \"<por que>\""
[ "$URGENTE" = 1 ] || [ -z "$MOTIVO" ] || uso "--motivo so vale com --urgente"

REPO="$(git -C "$(dirname "$0")" rev-parse --show-toplevel)"
cd "$REPO"   # o gh e o portao leem o repositorio da pasta atual
busca_master
SHA="$(git -C "$REPO" rev-parse --verify 'origin/master^{commit}')"
if [ -n "${CONSOLE_SHA_ESPERADO:-}" ]; then
  [[ "$CONSOLE_SHA_ESPERADO" =~ ^[0-9a-f]{40}$ ]] || { echo 'ERRO: CONSOLE_SHA_ESPERADO exige SHA completo.' >&2; exit 2; }
  [ "$SHA" = "$CONSOLE_SHA_ESPERADO" ] || { echo "ERRO: master divergiu do SHA revisado; nada publicado." >&2; exit 7; }
fi
echo "==> Console de ${SHA:0:8} ($(git -C "$REPO" log -1 --format=%s "$SHA" | cut -c1-70))"
copia_do_master origin/master "$SO_MONTAR" console-deploy.sh
[ "$SO_MONTAR" = 1 ] || portao_ci "$SHA"

API_SHA="$(curl -s -m 15 "$URL_VERSAO_API" | sed -n 's/.*"buildSha":"\([0-9a-f]*\)".*/\1/p' || true)"
if [ -z "$API_SHA" ]; then
  echo "    AVISO: nao li o SHA da API em $URL_VERSAO_API" >&2
elif [ "$API_SHA" != "$SHA" ]; then
  echo "    AVISO: a API em producao esta em ${API_SHA:0:8}, nao em ${SHA:0:8}. Publique a API do mesmo SHA (vps-deploy.sh)." >&2
fi

TMP="$(mktemp -d)"
trap 'rm -rf "$TMP"' EXIT
git -C "$REPO" archive "$SHA" EasyStock.Console | tar -x -C "$TMP"
(
  cd "$TMP/EasyStock.Console"
  npm ci --no-audit --no-fund --loglevel=error >/dev/null
  CONSOLE_SHA="$SHA" VITE_FONTE_DADOS=api VITE_API_BASE= npm run build >/dev/null
)
DIST="$TMP/EasyStock.Console/dist"
printf '{"sha":"%s"}\n' "$SHA" > "$DIST/versao.json"

# Desde a #2254 o JS fica em assets/ com hash no nome; as marcas são procuradas no dist inteiro.
grep -q 'easystok-console-sha' "$DIST/index.html" || { echo "ERRO: o index.html montado nao tem o SHA" >&2; exit 1; }
for marca in 'google/config' 'api/atendimento/conversas'; do
  grep -rqF "$marca" "$DIST" || { echo "ERRO: o console montado nao tem '$marca'" >&2; exit 1; }
done
ASSET="$(cd "$DIST" && ls assets/index-*.js 2>/dev/null | head -1)"
[ -n "$ASSET" ] || { echo "ERRO: o console montado nao tem assets/index-*.js" >&2; exit 1; }
echo "==> Montado: $(ls "$DIST" | tr '\n' ' ')(index.html $(wc -c < "$DIST/index.html") bytes, assets $(du -sk "$DIST/assets" | cut -f1) KB), modo API e login Google conferidos"

if [ "$SO_MONTAR" = 1 ]; then
  echo "==> --so-montar: nada foi publicado."
  exit 0
fi

TS="$(date -u +%Y%m%dT%H%M%SZ)"
NOVO="$DESTINO/.novo-$TS-$$"   # so desta publicacao (#4208) e no mesmo disco, para a troca ser um mv
MODO=console; [ "$URGENTE" = 0 ] || MODO=console-urgente
registra() { # as seis colunas do vps-deploy.sh; o texto vai pelo stdin do ssh, sem passar pelo shell de la
  local rc=$?
  printf '%s\t%s\t%s\trc=%s\t%s\t%s\n' "$(date -u +%Y-%m-%dT%H:%M:%SZ)" "$MODO" "${SHA:0:8}" "$rc" "$(quem_publica)" "$MOTIVO" \
    | ssh -o BatchMode=yes "$VPS_HOST" "rm -rf '$NOVO'; cat >> \"\$HOME/build/deploy-history.log\"" \
    || echo "AVISO: esta publicacao (rc=$rc) nao ficou no historico de deploy." >&2
  rm -rf "$TMP"
}
trap 'exit 129' HUP; trap 'exit 130' INT; trap 'exit 143' TERM   # sem isto a interrupcao iria ao historico como rc=0
trap registra EXIT
VPS_HOST="$VPS_HOST" bash "$REPO/scripts/deploy/console-cache.sh"
scp -rq "$DIST" "$VPS_HOST:$NOVO"
# Montar e enviar demora: se o master andou nesse tempo, a troca poria a versao antiga por cima da nova.
if [ "$URGENTE" = 0 ]; then busca_master; master_andou "$SHA"; fi
# Uma troca por vez, na trava do vps-deploy.sh (#4208). Montagem e envio ficam fora dela.
ssh -o BatchMode=yes "$VPS_HOST" bash -s -- "$DESTINO" "$NOVO" "$TS" <<'REMOTE'
set -euo pipefail
destino="$1"; novo="$2"; ts="$3"
exec 9>/tmp/easystok-deploy.lock
flock -n 9 || { echo "ERRO: outro deploy em andamento (trava /tmp/easystok-deploy.lock); esta publicacao nao trocou a pagina. Rode de novo quando ele terminar." >&2; exit 3; }
cp "$destino/index.html" "$destino/index.html.antes-$ts"
if [ -f "$destino/versao.json" ]; then cp "$destino/versao.json" "$destino/versao.json.antes-$ts"; fi
# assets/ sobe antes do index.html e nunca é apagado: a aba aberta na versão anterior
# ainda acha os pedaços que carrega sob demanda (#2254).
find "$novo" -mindepth 1 -maxdepth 1 ! -name index.html ! -name versao.json -exec cp -r -t "$destino" {} +
# O manifesto muda por último: uma aba só anuncia uma versão já publicada.
if ! { mv "$novo/index.html" "$destino/index.html" && mv "$novo/versao.json" "$destino/versao.json"; }; then
  cp "$destino/index.html.antes-$ts" "$destino/index.html"
  if [ -f "$destino/versao.json.antes-$ts" ]; then cp "$destino/versao.json.antes-$ts" "$destino/versao.json"; fi
  echo 'ERRO: troca incompleta; versão anterior restaurada.' >&2
  exit 1
fi
REMOTE

NO_AR="$(curl -s -m 15 "$URL_CONSOLE/" | sed -n 's/.*easystok-console-sha" content="\([0-9a-f]*\)".*/\1/p' | head -1)"
if [ "$NO_AR" != "$SHA" ]; then
  echo "ERRO: servido '${NO_AR:0:8}', esperado '${SHA:0:8}'. Backup: $DESTINO/index.html.antes-$TS" >&2
  exit 9
fi
VERSAO_NO_AR="$(curl -fsS -m 15 "$URL_CONSOLE/versao.json" | sed -n 's/.*"sha":"\([0-9a-f]*\)".*/\1/p')"
[ "$VERSAO_NO_AR" = "$SHA" ] || { echo "ERRO: manifesto de versao divergente." >&2; exit 9; }
curl -fsSI -m 15 "$URL_CONSOLE/" | grep -iq '^cache-control:.*no-store' || { echo "ERRO: HTML sem a politica no-store no Caddy." >&2; exit 9; }
curl -fsSI -m 15 "$URL_CONSOLE/$ASSET" | grep -iq '^cache-control:.*immutable' || { echo "ERRO: $ASSET sem cache imutavel no Caddy." >&2; exit 9; }
FAVICON_ICO="$(curl -s -o /dev/null -w '%{http_code}' -m 15 "$URL_CONSOLE/favicon.ico")"
[ "$FAVICON_ICO" = 404 ] || { echo "ERRO: /favicon.ico respondeu $FAVICON_ICO; esperado 404, nao o app inteiro." >&2; exit 9; }
echo "==> OK: console ${SHA:0:8} no ar. Backup do anterior: $DESTINO/index.html.antes-$TS"
