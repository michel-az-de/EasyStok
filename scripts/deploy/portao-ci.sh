#!/usr/bin/env bash
# =============================================================================
# portao-ci.sh - portao de CI dos deploys (#4181). O vps-deploy.sh e o
# console-deploy.sh carregam este arquivo; sozinho ele nao faz nada.
#
# Regra: nada muda em producao antes de os cinco workflows do master ficarem verdes
# para o commit que sobe. build-images.yml e secret-scan.yml rodam em todo push: vale
# o run do proprio commit. Os outros tres tem filtro de caminho e nao rodam em todo
# commit: vale o run mais novo entre os commits em que o conteudo que o workflow
# confere e identico ao do que sobe:
#   ci.yml       tudo, menos docs/plan, docs/dev e changelog.d
#   ci-docs.yml  docs/plan, docs/dev e changelog.d
#   console.yml  EasyStock.Console (com um verde identico, run novo em andamento nao segura)
#
# Verde: segue. Em andamento: espera ate ESPERA_CI. Vermelho, cancelado ou prazo esgotado:
# sai 10. Run ausente ou GitHub sem resposta: tenta mais tres vezes (o run leva ate 42 s para
# aparecer depois do merge) e sai 10. Se o master andar nesse tempo, sai 7 em vez de 10.
# Emergencia: --urgente --motivo "<por que>" pula o portao, pede para digitar o sha (ou
# URGENTE_CONFIRMA=<sha8>) e fica no historico de deploy.
#
# Variaveis: ESPERA_CI (3600 s; o console mais lento medido levou 51 min) e
# ESPERA_CI_PASSO (20 s; cada volta so consulta o que ainda nao esta verde).
# =============================================================================
ESPERA_CI="${ESPERA_CI:-3600}"
ESPERA_CI_PASSO="${ESPERA_CI_PASSO:-20}"
PORTAO="ci.yml ci-docs.yml build-images.yml secret-scan.yml console.yml"
AQUI="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
# Caminho completo: o console muda de pasta. basename: do PowerShell, o $0 pode vir com barra invertida.
ESTE_SCRIPT="$AQUI/$(basename "$0")"

uso() { echo "ERRO: $*" >&2; sed -n '/^# Uso:/,/^# Saidas:/p' "$ESTE_SCRIPT" | sed '$d; s/^# \{0,1\}//' >&2; exit 2; }
recusa_com() { # $1 = codigo de saida; $2... = linhas
  local rc="$1"; echo "RECUSADO: $2" >&2; shift 2
  [ $# = 0 ] || printf '%s\n' "$@" >&2
  exit "$rc"
}

# Colunas do deploy-history.log: sem tab nem quebra de linha.
coluna() { printf '%s' "${1//[$'\t\n\r']/ }"; }
quem_publica() { coluna "$(git config user.name || true) <$(git config user.email || true)> em ${USER:-${USERNAME:-?}}@$(hostname 2>/dev/null || echo '?')"; }

# Rollback e --urgente so seguem com o sha digitado ou na variavel. $1 = o que; $2 = variavel; $3 = sha curto.
confirma() {
  local resp="${!2:-}"
  if [ -z "$resp" ] && [ -t 0 ]; then read -r -p "Digite $3 para confirmar $1: " resp; fi
  [ "$resp" = "$3" ] || { echo "ERRO: $1 sem confirmacao; digite exatamente $3 (ou $2=$3)." >&2; exit 8; }
}

# Atualiza o origin/master; sem ele nao se sabe o que publicar. $@ = linhas a mais na recusa.
# --foreground: sem ele o timeout esconde o Ctrl-C do terminal e o script seguiria para a publicacao.
busca_master() {
  timeout --foreground 120 git fetch -q origin || recusa_com 10 \
    "git fetch origin falhou ou passou de 120 s; sem o origin/master atual nao da para conferir o SHA. Nada foi tocado em producao." "$@"
}

# Copia antiga (worktree parado) nao tem as guardas novas: so roda a do master.
# $1 = ref do master; $2 = 1 so avisa; $3 = nome do publicador no master, ainda que a copia em uso tenha outro.
copia_do_master() {
  local f copia esperado msg
  for f in "$3" portao-ci.sh; do
    copia="$AQUI/$f"; [ "$f" = portao-ci.sh ] || copia="$ESTE_SCRIPT"
    esperado="$(git rev-parse -q --verify "$1:scripts/deploy/$f" || true)"
    [ -n "$esperado" ] && [ "$(git hash-object --stdin --path="scripts/deploy/$f" < "$copia")" != "$esperado" ] || continue
    msg="esta copia do $f ($copia) difere da do origin/master: script desatualizado ou alterado. Rode o do master atualizado."
    if [ "$2" = 1 ]; then echo "AVISO: $msg" >&2; else recusa_com 7 "$msg"; fi
  done
}

# Caminhos que o workflow confere, um por linha; nada = roda em todo push. Iguais aos paths do yml: portao-ci.test.sh
# confere. O :(top) vale para a arvore inteira mesmo com o script rodando de uma subpasta.
caminhos_ci() {
  case "$1" in
    ci.yml) printf ':(top,exclude)%s\n' docs/plan docs/dev changelog.d ;;
    ci-docs.yml) printf ':(top)%s\n' docs/plan docs/dev changelog.d ;;
    console.yml) echo ':(top)EasyStock.Console' ;;
  esac
}

# Runs de push do workflow $1 no master, do mais novo ao mais antigo: "<workflow> <sha> <estado> <url>".
# estado = andamento ou a conclusao do GitHub. Sem resposta: "<workflow> sem-resposta <motivo>".
runs_ci() {
  local s
  if s="$(timeout 60 gh run list --workflow "$1" --branch master --event push --limit 10 --json headSha,status,conclusion,url \
      -q ".[] | \"$1 \(.headSha) \(if .status == \"completed\" then .conclusion else \"andamento\" end) \(.url)\"" 2>&1)"; then
    printf '%s\n' "$s"
  else
    printf '%s sem-resposta %s\n' "$1" "${s##*$'\n'}"
  fi
}

# Estado do workflow $1 para o commit $2, lido de $RUNS: verde, andamento, vermelho, ausente ou sem-resposta, e o detalhe.
estado_ci() {
  local caminhos wf sha st url visto=ausente
  mapfile -t caminhos < <(caminhos_ci "$1")
  while read -r wf sha st url; do
    [ "$wf" = "$1" ] || continue
    [ "$sha" != sem-resposta ] || { echo "sem-resposta $st $url"; return; }
    [ "$sha" = "$2" ] || { [ "${#caminhos[@]}" -gt 0 ] && git diff --quiet "$sha" "$2" -- "${caminhos[@]}" 2>/dev/null; } || continue
    case "$st" in
      success) echo "verde ${sha:0:8}"; return ;;
      andamento) visto="andamento $url"; [ "$1" = console.yml ] || break ;;
      *) [ "$visto" != ausente ] || visto="vermelho $st em ${sha:0:8}, $url"; break ;;
    esac
  done <<<"$RUNS"
  echo "$visto"
}

# Sai 7 se o origin/master, ja atualizado por git fetch, tem commit que $1 nao tem.
master_andou() {
  local novo; novo="$(git rev-parse --verify 'origin/master^{commit}')"
  git merge-base --is-ancestor "$novo" "$1" || recusa_com 7 \
    "durante a espera o origin/master avancou para ${novo:0:8} e ${1:0:8} ficou para tras; publicar desfaz em producao:" \
    "$(git log --format='  %h %s' -10 "$1..$novo")" \
    "Para publicar o master atual: scripts/deploy/${ESTE_SCRIPT##*/}"
}

# So volta com os cinco verdes ou com --urgente ($URGENTE e $MOTIVO de quem chama).
# $1 = sha completo; $2 = 1 no dry-run: consulta uma vez, sem esperar nem pedir confirmacao.
portao_ci() {
  local sha="$1" ensaio="${2:-0}" inicio=$SECONDS aviso=0 cego=0 pendentes="$PORTAO" verdes=""
  local wf st pior detalhe faltam titulo RUNS
  if [ "$URGENTE" = 1 ]; then
    [ "$ensaio" = 1 ] || confirma "o --urgente" URGENTE_CONFIRMA "${sha:0:8}"
    echo "    portao: PULADO (--urgente). Motivo: $MOTIVO"; return 0
  fi
  [[ "$ESPERA_CI $ESPERA_CI_PASSO" =~ ^[0-9]+\ [0-9]+$ ]] || uso "ESPERA_CI e ESPERA_CI_PASSO sao segundos, so o numero"
  while :; do
    RUNS="$({ timeout 60 git fetch -q origin 2>/dev/null || echo 'git sem-resposta'; } & for wf in $pendentes; do runs_ci "$wf" & done; wait)"
    master_andou "$sha"
    pior="" detalhe="" faltam="" titulo=""
    if grep -q '^git sem-resposta' <<<"$RUNS"; then pior=ausente; detalhe="  git fetch origin: sem resposta"$'\n'; fi
    for wf in $pendentes; do
      st="$(estado_ci "$wf" "$sha")"
      case "$st" in
        verde*) verdes+=" ${wf%.yml}@${st#verde }"; continue ;;
        vermelho*) pior=vermelho ;;
        andamento*) ;;
        *) [ "$pior" = vermelho ] || pior=ausente ;;
      esac
      faltam+=" $wf"; detalhe+="  ${wf%.yml}: $st"$'\n'
    done
    pendentes="$faltam"
    [ -n "$detalhe" ] || { echo "    portao: CI verde ($(xargs <<<"$verdes"))"; return 0; }

    if [ "$pior" = ausente ]; then cego=$((cego + 1)); else cego=0; fi
    if [ "$pior" = vermelho ]; then titulo="workflow sem sucesso"
    elif [ "$cego" -gt 3 ] || [ "$ensaio$cego" = 11 ]; then titulo="run ausente ou GitHub sem resposta"
    elif [ "$ensaio" = 1 ]; then echo "    portao: o deploy esperaria:${pendentes//.yml/} (teto ${ESPERA_CI}s)"; return 0
    elif [ $((SECONDS - inicio)) -ge "$ESPERA_CI" ]; then titulo="prazo de ${ESPERA_CI}s esgotado"; fi
    if [ -n "$titulo" ]; then
      # O push seguinte cancela o build-images deste sha: se o master andou depois do fetch acima, a causa e essa.
      timeout 60 git fetch -q origin 2>/dev/null || true
      master_andou "$sha"
      recusa_com 10 "portao de CI de ${sha:0:8}, $titulo. Nada foi tocado em producao." "${detalhe%$'\n'}" \
        "Refaca o run que falhou (gh run rerun <id> --failed) ou espere o verde, e rode de novo." \
        "Emergencia: --urgente --motivo \"<por que>\" pula o portao e fica no historico de deploy."
    fi

    if [ "$SECONDS" -ge "$aviso" ]; then echo "    portao: esperando${pendentes//.yml/}; $((SECONDS - inicio))s de ${ESPERA_CI}s"; aviso=$((SECONDS + 60)); fi
    sleep "$ESPERA_CI_PASSO"
  done
}
