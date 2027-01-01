#!/usr/bin/env bash
# Testes do portao de CI (#4181) nos dois publicadores: git real em repositorio temporario; gh, ssh, scp, npm, curl e
# timeout falsos. Nada sai da maquina. Os casos comuns rodam no vps-deploy.sh e no console-deploy.sh.
# Uso: bash scripts/deploy/portao-ci.test.sh [pasta com os scripts anteriores, para a prova Red]
set -euo pipefail
cd "$(dirname "$0")"
FONTE="$(cd "${1:-.}" && pwd)"
WF="$(git rev-parse --show-toplevel)/.github/workflows"
BASE="$(mktemp -d)"
trap 'rm -rf -- "$BASE"' EXIT

confere() { if grep -q -- "$2" <<<"$3"; then echo "ok   $1"; else echo "FAIL $1: esperava '$2'"; sed 's/^/     /' <<<"$3"; fi; }
confere_sem() { if grep -q -- "$2" <<<"$3"; then echo "FAIL $1: nao esperava '$2'"; sed 's/^/     /' <<<"$3"; else echo "ok   $1"; fi; }

# ---------------------------------------------------------------- dubles, em $W/bin
# Os publicadores rodam de verdade aqui. Duas travas contra producao: servidor e enderecos .invalid, e nada roda se
# algum duble nao for o primeiro do PATH.
FORA=(VPS_HOST=servidor.invalid URL_CONSOLE=https://console.invalid URL_VERSAO_API=https://api.invalid/health/version)
DUBLES="gh ssh scp npm curl timeout mv"
dubles() {
  mkdir -p "$W/bin" "$W/casa/build"
  # gh: a consulta n de cada workflow le a mesa.n (ou a ultima que houver). FAKE_GH: fora = sem GitHub; soluco = a
  # 1a consulta do secret-scan falha; pendurado = demora 3 s; sem-git = o 1o git fetch passa e o do portao falha;
  # sem-git-nunca = nem o 1o; ctrl-c = Ctrl-C no git fetch: o git so recebe o sinal com --foreground.
  # FAKE_AVANCA=<sha>: o master anda na 1a consulta do CI.
  cat > "$W/bin/gh" <<'DUBLE'
#!/usr/bin/env bash
echo gh >> "$W/chamadas"
case "$*" in "run list --workflow "*" --branch master --event push "*) ;; *) echo "gh inesperado: $*" >&2; exit 90 ;; esac
wf="$4"; n=$(( $(cat "$W/n.$wf" 2>/dev/null || echo 0) + 1 )); echo "$n" > "$W/n.$wf"
[ "$wf$n" != ci.yml1 ] || [ -z "${FAKE_AVANCA:-}" ] || git --git-dir="$W/origin.git" update-ref refs/heads/master "$FAKE_AVANCA"
case "${FAKE_GH:-}$wf$n" in
  fora*|solucosecret-scan.yml1) echo "error connecting to api.github.com" >&2; exit 1 ;;
  pendurado*) sleep 3 ;;
esac
while [ ! -f "$W/mesa.$n" ]; do n=$((n - 1)); done
grep "^$wf " "$W/mesa.$n" || true
DUBLE
  # timeout: com o gh pendurado, o prazo do portao vira 1 s.
  cat > "$W/bin/timeout" <<'DUBLE'
#!/usr/bin/env bash
case "${FAKE_GH:-} $*" in
  "pendurado "*" gh "*) set -- 1 "${@:2}" ;;
  "sem-git "*" git "*) [ ! -f "$W/n.git" ] || exit 124; touch "$W/n.git" ;;
  "sem-git-nunca "*" git "*) exit 124 ;;
  "ctrl-c "*" git "*) kill -INT "$PPID"; [ "$1" != --foreground ] || kill -INT $$ ;;
esac
exec "$TIMEOUT_REAL" "$@"
DUBLE
  # ssh: o do console roda o comando aqui, com HOME de mentira e a trava do deploy em $W/trava; o do vps so guarda as
  # variaveis, porque o script remoto tem prova propria no vps-deploy.test.sh.
  cat > "$W/bin/ssh" <<'DUBLE'
#!/usr/bin/env bash
echo ssh >> "$W/chamadas"
shift 3
case "$*" in
  *SHA_FULL=*) cat >/dev/null; sed 's/ bash -c .*//' <<<"$*" | head -1 > "$W/publicado" ;;
  *) sed "s#/tmp/easystok-deploy.lock#$W/trava#" | HOME="$W/casa" sh -c "$*" ;;
esac
DUBLE
  # scp: FAKE_SCP_MASTER=<sha> = o master anda durante o envio; FAKE_SCP_ASSETS = depois dele, o servidor recusa a
  # copia dos assets.
  cat > "$W/bin/scp" <<'DUBLE'
#!/usr/bin/env bash
echo scp >> "$W/chamadas"
[ -z "${FAKE_SCP_FALHA:-}" ] || exit 1
[ -z "${FAKE_SCP_SINAL:-}" ] || kill -"$FAKE_SCP_SINAL" "$PPID"
[ -z "${FAKE_SCP_MASTER:-}" ] || git --git-dir="$W/origin.git" update-ref refs/heads/master "$FAKE_SCP_MASTER"
[ -z "${FAKE_SCP_ASSETS:-}" ] || { rm -r "$DESTINO/assets"; : > "$DESTINO/assets"; }
while [[ "$1" == -* ]]; do shift; done
cp -r "${@:1:$#-1}" "${!##*:}"
DUBLE
  # mv: a troca da pagina. FAKE_MV: falha = a do versao.json da erro; outra = antes da primeira, outra publicacao
  # comeca e termina.
  cat > "$W/bin/mv" <<'DUBLE'
#!/usr/bin/env bash
case "${FAKE_MV:-} $*" in
  "falha "*/versao.json) exit 1 ;;
  "outra "*/index.html) { FAKE_MV= bash "$W/c/scripts/deploy/console-deploy.sh" </dev/null 2>&1 && echo "rc=0" || echo "rc=$?"; } > "$W/outra" ;;
esac
exec "$MV_REAL" "$@"
DUBLE
  # O Git Bash nao tem flock: a mesma trava do sistema, pelo perl que vem com ele.
  command -v flock >/dev/null || cat > "$W/bin/flock" <<'DUBLE'
#!/usr/bin/env perl
use Fcntl ':flock';
open(my $trava, '>&=', $ARGV[-1]) or die "flock: $!";
exit(flock($trava, LOCK_EX | ($ARGV[0] eq '-n' ? LOCK_NB : 0)) ? 0 : 1);
DUBLE
  cat > "$W/bin/npm" <<'DUBLE'
#!/usr/bin/env bash
echo npm >> "$W/chamadas"
[ "$1" = run ] || exit 0
mkdir -p dist/assets
echo "<meta name=\"easystok-console-sha\" content=\"$CONSOLE_SHA\">" > dist/index.html
echo 'google/config api/atendimento/conversas' > dist/assets/index-x.js
DUBLE
  cat > "$W/bin/curl" <<'DUBLE'
#!/usr/bin/env bash
echo curl >> "$W/chamadas"
case "$*" in
  *ghcr.io/token*) echo '{"token":"t"}' ;;
  *manifests*|*health/version*) ;;
  *favicon.ico*) printf 404 ;;
  *-fsSI*assets*) echo 'cache-control: public, immutable' ;;
  *-fsSI*) echo 'cache-control: no-store' ;;
  *versao.json*) cat "$DESTINO/versao.json" ;;
  *) cat "$DESTINO/index.html" ;;
esac
DUBLE
  chmod +x "$W"/bin/*
  local d
  for d in $DUBLES; do
    [ "$(PATH="$W/bin:$PATH" bash -c "command -v $d")" = "$W/bin/$d" ] || { echo "FAIL dubles: $d de verdade no PATH; nada foi executado"; exit 1; }
  done
}

# ---------------------------------------------------------------- master de mentira
# A (tudo) <- K (pasta do console) <- C (codigo) <- D (documento)
g() { git -C "$W/c" -c user.name=t -c user.email=t@t -c core.autocrlf=false "$@"; }
muda() { mkdir -p "$W/c/$(dirname "$1")"; echo "$RANDOM$RANDOM" > "$W/c/$1"; g add "$1"; g commit -q -m "muda $1"; }
repositorio() {
  git init -q --bare "$W/origin.git"; git clone -q "$W/origin.git" "$W/c" 2>/dev/null; g checkout -q -b master
  mkdir -p "$W/c/scripts/deploy"
  cp "$FONTE"/{vps,console}-deploy.sh "$W/c/scripts/deploy/"
  [ ! -f "$FONTE/portao-ci.sh" ] || cp "$FONTE/portao-ci.sh" "$W/c/scripts/deploy/"
  echo 'exit 0' > "$W/c/scripts/deploy/console-cache.sh"
  g add scripts; muda EasyStock.Console/x; muda docs/plan/x.md; A="$(g rev-parse HEAD)"
  muda EasyStock.Console/x; K="$(g rev-parse HEAD)"
  muda src/x.cs; C="$(g rev-parse HEAD)"
  muda docs/plan/x.md; D="$(g rev-parse HEAD)"
  g push -q origin master
}
ponta() { PONTA="$1"; git --git-dir="$W/origin.git" update-ref refs/heads/master "${!1}"; }

# mesa [<workflow>@<commit>=<estado>...]: os runs de push do master ate a ponta, do mais novo ao mais antigo, com os
# filtros de caminho reais: documento nao roda CI nem console; codigo nao roda CI docs nem console. Tudo verde, salvo o
# que o caso pedir; "=-" tira o run. console@C e ci@D so existem a pedido: run novo com o conteudo igual ao do anterior.
mesa() {
  local run wf c estado troca
  for run in ci@{D,C,K,A} ci-docs@{D,A} build-images@{D,C,K,A} secret-scan@{D,C,K,A} console@{C,K,A}; do
    wf="${run%@*}" c="${run#*@}" estado=success
    [[ "$run" != @(console@C|ci@D) ]] || estado=-
    for troca in "$@"; do [ "${troca%=*}" != "$run" ] || estado="${troca#*=}"; done
    [[ "$estado" = - || "$c$PONTA" = @(DC|DK|CK) ]] || echo "$wf.yml ${!c} $estado https://gh.teste/$wf/$c"
  done
}
rodadas() { local n=0 m; rm -f "$W"/mesa.*; for m in "$@"; do n=$((n + 1)); echo "$m" > "$W/mesa.$n"; done; }

# roda [VAR=valor...] -- [args]: executa o publicador $S; imprime rc, saida, dubles chamados e o que chegou ao servidor.
# Roda da subpasta scripts/deploy: caminho do git sem :(top) compararia a pasta errada e daria tudo como identico.
PASTA=scripts/deploy
roda() {
  local envs=() rc out
  while [ "$1" != -- ]; do envs+=("$1"); shift; done; shift
  rm -rf "$W"/n.* "$W"/{chamadas,publicado,outra,destino} "$W/casa/build/deploy-history.log"
  mkdir -p "$W/destino/assets"; echo velho | tee "$W"/destino/{index.html,versao.json} > "$W/destino/assets/antigo.js"
  out="$(cd "$W/c/$PASTA" && env --default-signal=INT W="$W" PATH="$W/bin:$PATH" TIMEOUT_REAL="$TIMEOUT_REAL" MV_REAL="$MV_REAL" "${FORA[@]}" DESTINO="$W/destino" \
    ESPERA_CI_PASSO=0 "${envs[@]}" bash "${CAMINHO:-$W/c/scripts/deploy}/${COPIA:-$S-deploy.sh}" "$@" </dev/null 2>&1)" && rc=0 || rc=$?
  ! grep -q easystok-console-sha "$W/destino/index.html" || touch "$W/publicado"
  echo "rc=$rc"; echo "$out"
  echo "chamou=$(sort -u "$W/chamadas" 2>/dev/null | xargs)"
  echo "consultas=$(cat "$W/n.secret-scan.yml" 2>/dev/null || echo 0)"
  if [ -f "$W/publicado" ]; then echo "publicou=sim"; cat "$W/publicado"; else echo "publicou=nao"; fi
  cat "$W/casa/build/deploy-history.log" 2>/dev/null || true
  echo "no ar=$(cat "$W"/destino/{index.html,versao.json} | xargs)"
  echo "pasta=$(cd "$W/destino" && find . -type f | sed 's#^\./##; s#antes-[0-9TZ]*$#antes#' | sort | xargs)"
}
publica() { confere "$S: $1: exit 0" "^rc=0$" "$r"; confere "$S: $1: publica" "^publicou=sim$" "$r"; }
# recusa sem tocar em nada: nem servidor, nem npm, nem registro de imagens
barra() { confere "$S: $1: exit $2" "^rc=$2$" "$r"; confere "$S: $1: nada foi tocado" "^chamou=\(gh\)\{0,1\}$" "$r"; }

# ---------------------------------------------------------------- casos dos dois publicadores
cada_um() { # cada workflow, sozinho, vermelho ou ausente
  local run wf
  ponta C
  for run in ci@C ci-docs@A build-images@C secret-scan@C console@K; do
    wf="${run%@*}"
    rodadas "$(mesa "$run=failure")"; r="$(roda X= --)"; barra "$wf vermelho" 10
    confere "$S: $wf vermelho: mostra o run" "$wf: vermelho failure em .*https://gh.teste/$wf/" "$r"
    rodadas "$(mesa "$run=-")"; r="$(roda X= --)"; barra "$wf ausente" 10
    confere "$S: $wf ausente: diz qual" "$wf: ausente" "$r"
  done
}
espera() {
  ponta C
  rodadas "$(mesa ci@C=andamento)" "$(mesa ci@C=andamento)" "$(mesa)"; r="$(roda ESPERA_CI_PASSO=1 --)"
  publica "andamento e depois verde"
  confere "$S: andamento: diz por quem espera" "esperando ci;" "$r"
  confere "$S: andamento: so consulta de novo o que falta" "^consultas=1$" "$r"
  [ "$S" != vps ] || confere "vps: andamento: a espera vai para o historico" "ESPERA_S=[1-9]" "$r"
  rodadas "$(mesa ci@C=andamento)"; r="$(roda ESPERA_CI=1 --)"
  barra "andamento alem do prazo" 10; confere "$S: andamento alem do prazo: explica" "prazo de 1s esgotado" "$r"
  rodadas "$(mesa ci@C=andamento)" "$(mesa)"; r="$(PASTA=scripts/deploy CAMINHO=. roda ESPERA_CI=1s --)"; barra "prazo que nao e numero" 2
  confere "$S: prazo que nao e numero: mostra o uso" "^Uso:" "$r"
  rodadas "$(mesa ci@C=failure console@K=andamento)"; r="$(roda X= --)"
  barra "vermelho com outro em andamento" 10; confere_sem "$S: vermelho com outro em andamento: recusa na hora" "esperando" "$r"
  rodadas "$(mesa build-images@C=cancelled)"; r="$(roda X= --)"; barra "cancelado" 10
  rodadas "$(mesa secret-scan@C=-)"; r="$(roda X= --)"; confere "$S: ausente: tenta mais tres vezes" "^consultas=4$" "$r"
  rodadas "$(mesa secret-scan@C=-)" "$(mesa secret-scan@C=-)" "$(mesa)"; r="$(roda X= --)"; publica "run que demora a aparecer"
  rodadas "$(mesa)"
  r="$(roda FAKE_GH=fora --)"; barra "GitHub fora" 10; confere "$S: GitHub fora: mostra o erro" "sem-resposta error connecting" "$r"
  r="$(roda FAKE_GH=pendurado --)"; barra "GitHub pendurado" 10
  r="$(roda FAKE_GH=sem-git --)"; barra "git fetch sem resposta" 10
  r="$(roda FAKE_GH=soluco --)"; publica "uma consulta sem resposta"
  rodadas "$(mesa ci@C=andamento)"; r="$(roda "FAKE_AVANCA=$D" --)"
  barra "master andou na espera" 7; confere "$S: master andou na espera: explica" "avancou para ${D:0:8}" "$r"
  ponta C; rodadas "$(mesa build-images@C=cancelled)"; r="$(roda "FAKE_AVANCA=$D" --)"; barra "cancelado pelo push seguinte" 7
}
conteudo() {
  ponta C
  rodadas "$(mesa)"; PASTA=.; r="$(roda X= --)"; PASTA=scripts/deploy
  publica "tudo verde"; confere_sem "$S: tudo verde: nao espera" "esperando" "$r"
  confere "$S: tudo verde: CI do proprio commit" "ci@${C:0:8}" "$r"
  confere "$S: pasta do console igual: vale o verde do commit que a mudou" "console@${K:0:8}" "$r"
  rodadas "$(mesa console@C=andamento)"; r="$(roda X= --)"
  publica "console de novo com a pasta igual"; confere_sem "$S: console de novo com a pasta igual: nao espera" "esperando" "$r"
  rodadas "$(mesa console@C=failure)"; r="$(roda X= --)"; barra "console vermelho mais novo com a pasta igual" 10
  rodadas "$(mesa console@C=andamento console@K=failure)" "$(mesa console@C=success)"; r="$(roda X= --)"
  publica "console refeito depois de um vermelho"
  ponta D
  rodadas "$(mesa)"; r="$(roda X= --)"; publica "commit so de documento"
  confere "$S: commit so de documento: vale o CI do codigo" "ci@${C:0:8}" "$r"
  rodadas "$(mesa ci@C=andamento)"; r="$(roda ESPERA_CI=0 --)"; barra "documento por cima de codigo com CI em andamento" 10
  rodadas "$(mesa ci-docs@D=andamento)"; r="$(roda ESPERA_CI=0 --)"; barra "documento mudou e o CI docs corre" 10
  rodadas "$(mesa ci@D=andamento)"; r="$(roda ESPERA_CI=0 --)"; barra "CI do proprio commit corre, com verde igual mais antigo" 10
  ponta K
  rodadas "$(mesa console@K=andamento)"; r="$(roda ESPERA_CI=0 --)"; barra "pasta do console mudou e o run corre" 10
}
emergencia() {
  local motivo='login fora; "conserto" em $HOME'
  ponta K; rodadas "$(mesa ci@K=failure)"
  r="$(roda X= -- --urgente)"; barra "--urgente sem motivo" 2; confere "$S: --urgente sem motivo: explica" "exige --motivo" "$r"
  r="$(roda X= -- --urgente --motivo ' ')"; barra "--urgente com motivo em branco" 2
  r="$(roda X= -- --motivo teste)"; barra "--motivo sozinho" 2
  r="$(roda X= -- --nao-existe)"; barra "opcao desconhecida" 2
  r="$(roda X= -- --urgente --motivo teste)"; barra "--urgente sem confirmacao" 8
  r="$(roda "URGENTE_CONFIRMA=${C:0:8}" -- --urgente --motivo teste)"; barra "--urgente com outro sha confirmado" 8
  r="$(roda "URGENTE_CONFIRMA=${K:0:8}" -- --urgente --motivo "$motivo")"
  publica "--urgente completo"; confere_sem "$S: --urgente completo: nao consulta o GitHub" "^chamou=.*gh" "$r"
  "emergencia_$S"
  ponta C; rodadas "$(mesa)"
  r="$(roda FAKE_GH=sem-git-nunca --)"; barra "GitHub fora desde o comeco" 10
  r="$(roda FAKE_GH=ctrl-c --)"; barra "Ctrl-C no git fetch" 130
  { cat "$W/c/scripts/deploy/$S-deploy.sh"; echo '# outra versao'; } > "$W/c/scripts/deploy/outro.sh"
  r="$(COPIA=outro.sh roda X= --)"; barra "copia alterada com outro nome" 7
  [ "$S" != vps ] || { r="$(roda MSYS_NO_PATHCONV=1 --)"; publica "Git Bash sem conversao de caminho"; }
  echo '# outra versao' >> "$W/c/scripts/deploy/portao-ci.sh"
  r="$(roda X= --)"; barra "portao-ci.sh diferente do master" 7
}
emergencia_vps() {
  confere "vps: --urgente: modo e motivo vao para o historico" 'MODO=urgente .*MOTIVO=login\\ fora' "$r"
  r="$(roda X= -- --urgente --rollback "$A" --motivo teste)"; barra "--urgente com --rollback" 2
  r="$(roda "ROLLBACK_CONFIRMA=${K:0:8}" -- --rollback "$K" --motivo teste)"; barra "--rollback do topo do master" 7
  r="$(roda X= -- --local)"; barra "--local com CI vermelho" 10
  r="$(roda X= -- "$D")"; barra "commit que ainda nao esta no master" 10
  r="$(roda X= -- --dry-run)"; barra "dry-run com CI vermelho" 10
  rodadas "$(mesa secret-scan@K=-)"; r="$(roda X= -- --dry-run)"; barra "dry-run com run ausente" 10
  confere "vps: dry-run com run ausente: consulta uma vez" "^consultas=1$" "$r"
  rodadas "$(mesa ci@K=andamento)"; r="$(roda X= -- --dry-run)"
  confere "vps: dry-run em andamento: exit 0" "^rc=0$" "$r"
  confere "vps: dry-run em andamento: avisa sem esperar" "o deploy esperaria: ci (" "$r"
}
velho() { confere "console: $1: a versao anterior segue no ar" "^no ar=velho velho$" "$r"; }
intacta() { velho "$1"; confere "console: $1: nada sobra na pasta" "^pasta=assets/antigo.js index.html versao.json$" "$r"; }
emergencia_console() {
  local trocada="^pasta=assets/antigo.js assets/index-x.js index.html index.html.antes versao.json versao.json.antes$"
  confere "console: --urgente: historico com modo, autor e motivo" "Z	console-urgente	${K:0:8}	rc=0	.* em .*	login fora; \"conserto\" em \$HOME$" "$r"
  rodadas "$(mesa)"
  r="$(roda X= --)"; confere "console: historico do deploy comum" "Z	console	${K:0:8}	rc=0	.* em .*	$" "$r"
  confere "console: deploy comum: assets antigos e a copia da versao anterior ficam" "$trocada" "$r"
  r="$(roda FAKE_MV=falha --)"; confere "console: troca que falha: exit 1" "^rc=1$" "$r"; velho "troca que falha"
  r="$(roda FAKE_MV=outra --)"; publica "duas publicacoes juntas: a primeira"
  confere "console: duas publicacoes juntas: so a primeira mexe na pasta" "$trocada" "$r"
  confere "console: duas publicacoes juntas: a segunda fica no historico" "Z	console	${K:0:8}	rc=3	" "$r"
  confere "console: duas publicacoes juntas: a segunda sai com 3" "^rc=3$" "$(cat "$W/outra")"
  confere "console: duas publicacoes juntas: a segunda diz por que" "outro deploy em andamento" "$(cat "$W/outra")"
  exec 8> "$W/trava"; PATH="$W/bin:$PATH" flock 8; r="$(roda X= --)"; exec 8>&-
  confere "console: durante um deploy da API: exit 3" "^rc=3$" "$r"; intacta "durante um deploy da API"
  r="$(roda "FAKE_SCP_MASTER=$C" --)"; confere "console: master andou antes da troca: exit 7" "^rc=7$" "$r"; intacta "master andou antes da troca"
  ponta K
  r="$(roda "FAKE_SCP_MASTER=$C" "URGENTE_CONFIRMA=${K:0:8}" -- --urgente --motivo teste)"; publica "--urgente com o master andando"
  ponta K
  r="$(roda FAKE_SCP_ASSETS=1 --)"; confere "console: assets que nao copiam: exit 1" "^rc=1$" "$r"; velho "assets que nao copiam"
  r="$(roda FAKE_SCP_FALHA=1 --)"; confere "console: copia que falha: exit 1" "^rc=1$" "$r"
  confere "console: copia que falha: fica no historico" "Z	console	${K:0:8}	rc=1	" "$r"
  for s in HUP:129 INT:130 TERM:143; do
    r="$(roda "FAKE_SCP_SINAL=${s%:*}" --)"; confere "console: copia interrompida por ${s%:*}: exit ${s#*:}" "^rc=${s#*:}$" "$r"
    confere "console: copia interrompida por ${s%:*}: fica no historico" "Z	console	${K:0:8}	rc=${s#*:}	" "$r"
    intacta "copia interrompida por ${s%:*}"
  done
  r="$(roda X= -- --so-montar)"; confere "console: --so-montar: exit 0" "^rc=0$" "$r"
  confere "console: --so-montar: so monta" "^chamou=curl npm$" "$r"
  echo '# outra versao' >> "$W/c/scripts/deploy/console-deploy.sh"; r="$(roda X= --)"; barra "console-deploy.sh diferente do master" 7
  g checkout -q -- scripts/deploy/console-deploy.sh
}

# ---------------------------------------------------------------- a tabela do portao e os filtros dos workflows
filtro() { # caminhos do gatilho push do workflow $1 na chave $2 (paths ou paths-ignore), sem o /** do fim
  awk -v chave="    $2:" '/^[a-z]/ || /^  [a-z]/ { push = /^  push:/ } /^( {4})?[a-z]/ { dentro = push && index($0, chave) == 1 } dentro' "$WF/$1" \
    | grep -o "'[^']*'" | tr -d "'" | sed 's#/\*\*$##' | sort
}
tabela() {
  . "$FONTE/portao-ci.sh"
  portao() { caminhos_ci "$1" | sed 's/^:([^)]*)//' | sort; }
  igual() { if [ "$2" = "$3" ]; then echo "ok   tabela: $1"; else echo "FAIL tabela: $1: o portao tem '$2' e o workflow '$3'"; fi; }
  igual "ci.yml" "$(portao ci.yml)" "$(filtro ci.yml paths-ignore)"
  igual "ci-docs.yml" "$(portao ci-docs.yml)" "$(filtro ci-docs.yml paths)"
  igual "console.yml dispara pela pasta" "$(portao console.yml)" "$(filtro console.yml paths | grep -x "$(portao console.yml)")"
  for w in build-images.yml secret-scan.yml; do igual "$w roda em todo push" "$(portao "$w")" "$(filtro "$w" paths)$(filtro "$w" paths-ignore)"; done
}

TIMEOUT_REAL="$(command -v timeout)" MV_REAL="$(command -v mv)"
for S in vps console; do
  for grupo in cada_um espera conteudo emergencia; do
    ( W="$BASE/$S-$grupo"; mkdir "$W"; dubles; repositorio; "$grupo" ) > "$BASE/$S-$grupo.txt" 2>&1 || echo "FAIL $S: $grupo parou no meio" >> "$BASE/$S-$grupo.txt" &
  done
done
tabela > "$BASE/tabela.txt" 2>&1 || echo "FAIL tabela: sem portao-ci.sh" >> "$BASE/tabela.txt"
wait
cat "$BASE"/*.txt | tee "$BASE/tudo"
falhas="$(grep -c '^FAIL' "$BASE/tudo" || true)"
[ "$falhas" = 0 ] || { echo "$falhas falha(s)"; exit 1; }
echo "todos os $(grep -c '^ok' "$BASE/tudo") casos passaram"
