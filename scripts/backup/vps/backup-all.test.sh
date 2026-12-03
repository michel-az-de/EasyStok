#!/usr/bin/env bash
# Testes dos itens do #3603 no backup-all.sh, sem tocar na VPS. Precisa de docker.
# Sobe um postgres:17 com roles parecidas com as do shared-postgres, roda backup_extras,
# restaura os globals num postgres:17 VAZIO e compara roles, senhas e membros.
# Uso: bash scripts/backup/vps/backup-all.test.sh
set -euo pipefail
export MSYS_NO_PATHCONV=1
cd "$(dirname "$0")"

# Fora de um Linux com GNU tar (Git Bash no Windows): roda a si mesmo num container com o docker do host.
if [ "${DENTRO:-0}" != 1 ]; then
  dir="$(pwd -W 2>/dev/null || pwd)"
  exec docker run --rm -e DENTRO=1 -v //var/run/docker.sock:/var/run/docker.sock -v "$dir":/s:ro docker:27-cli \
    sh -c 'apk add -q bash findutils coreutils tar gzip grep python3 >/dev/null && addgroup -S leitor && bash /s/backup-all.test.sh'
fi

falhas=0
ok()   { echo "ok   $1"; }
fail() { echo "FAIL $1"; [ -n "${2:-}" ] && echo "$2" | sed 's/^/     /' | head -20; falhas=$((falhas + 1)); }
igual() { if [ "$2" = "$3" ]; then ok "$1"; else fail "$1" "$(diff <(echo "$2") <(echo "$3") || true)"; fi; }

N=$$; NET=bkteste-net-$N; SRC=bkteste-src-$N; DST=bkteste-dst-$N; VOL=bkteste-wpp-$N
W="$(mktemp -d)"
limpa() { docker rm -f "$SRC" "$DST" >/dev/null 2>&1 || true; docker volume rm -f "$VOL" "volume-que-nao-existe-$N" >/dev/null 2>&1 || true
          docker network rm "$NET" >/dev/null 2>&1 || true; rm -rf "$W"; }
trap limpa EXIT

docker network create "$NET" >/dev/null
for c in "$SRC" "$DST"; do docker run -d --name "$c" --network "$NET" -e POSTGRES_PASSWORD=super postgres:17 >/dev/null; done
docker volume create "$VOL" >/dev/null
docker run --rm -v "$VOL":/d alpine:latest sh -c 'echo token-da-sessao > /d/casadababa.data.json'
espera() { for _ in $(seq 1 60); do docker exec "$1" pg_isready -U postgres -h localhost -q 2>/dev/null && return; sleep 1; done; }
espera "$SRC"; espera "$DST"; sleep 2
docker exec -i "$SRC" psql -U postgres -q -v ON_ERROR_STOP=1 >/dev/null <<'SQL'
CREATE ROLE easystock LOGIN PASSWORD 'senha-do-env' NOBYPASSRLS;
CREATE ROLE colunasdeluz_app LOGIN PASSWORD 'a';
CREATE ROLE colunasdeluz_owner LOGIN BYPASSRLS PASSWORD 'b';
CREATE ROLE baba_ro LOGIN PASSWORD 'c' CONNECTION LIMIT 3;
GRANT colunasdeluz_app TO colunasdeluz_owner;
GRANT pg_read_all_data TO baba_ro;
SQL

# stacks falsas: o vigente entra; historico e profundidade 3 ficam fora
S="$W/stacks"; mkdir -p "$S/easystok" "$S/shared" "$S/fma/backups"
echo PG_SUPER_PASSWORD=x > "$S/.backup-env"
echo SEGREDO=atual > "$S/easystok/.env"; echo SEGREDO=velho > "$S/easystok/.env.bak-1"
echo 'services: {}' > "$S/easystok/compose.yaml"; echo 'services: {}' > "$S/easystok/compose.wppconnect.yaml"
echo ':80' > "$S/shared/Caddyfile"; echo 'x' > "$S/fma/backups/compose.provisoria.yaml"

B="$W/backups"; mkdir -p "$B"
touch -d '7 days ago' "$B/pg-globals-velho.sql.gz" "$B/easystock-velho.dump" "$B/ez-uploads-data-velho.tar.gz"
touch -d '2 days ago' "$B/stacks-config-recente.tar.gz"

F="$W/fma-private"; C="$W/casa-data"; mkdir -p "$F" "$C"
python3 -c 'import sqlite3, sys
for p in sys.argv[1:]:
    c = sqlite3.connect(p); c.execute("pragma journal_mode=wal"); c.execute("create table t(x)")
    c.executemany("insert into t values (?)", [(i,) for i in range(3)]); c.commit()' "$F/captacao.sqlite3" "$C/scenarios.sqlite"
echo "{\"modelo\":\"base\"}" > "$F/settings.json"; echo modelo-grande > "$F/models.bin"

export BACKUP_SO_FUNCOES=1 DESTINO="$B" STACKS="$S" PG_HOST="$SRC" PG_NET="$NET" PG_SUPER_PASSWORD=super \
       GRUPO_LEITOR=leitor WPP_VOL="$VOL" RETENTION_DAYS=5 FMA_DIR="$F" CASA_DIR="$C"
# shellcheck source=backup-all.sh
source /s/backup-all.sh
# app escrevendo: 4 linhas que so existem no -wal enquanto o backup roda (um cp perderia)
python3 -c 'import sqlite3, sys, time
w = sqlite3.connect(sys.argv[1]); w.execute("pragma wal_autocheckpoint=0")
w.executemany("insert into t values (?)", [(i,) for i in range(4)]); w.commit()
open(sys.argv[1] + ".pronto", "w").close(); time.sleep(120)' "$F/captacao.sqlite3" & escritor=$!
for _ in $(seq 1 50); do [ -e "$F/captacao.sqlite3.pronto" ] && break; sleep 0.1; done
set +e; saida="$(backup_extras T1 2>&1)"; rc=$?; set -e
kill "$escritor" 2>/dev/null || true

# ---------------------------------------------------------------- gravacao
igual "backup_extras sai 0" "0" "$rc"
for a in pg-globals-T1.sql.gz stacks-config-T1.tar.gz wppconnect-tokens-T1.tar.gz dados-apps-T1.tar.gz; do
  igual "$a: 640 root:leitor" "640 root leitor" "$(stat -c '%a %U %G' "$B/$a" 2>&1)"
done
igual "nenhum .tmp sobra" "" "$(ls "$B" | grep '\.tmp$' || true)"

# ---------------------------------------------------------------- retencao
[ ! -e "$B/pg-globals-velho.sql.gz" ] && ok "poda pg-globals com mais de 5 dias" || fail "pg-globals velho nao foi podado"
[ -e "$B/stacks-config-recente.tar.gz" ] && ok "mantem stacks-config de 2 dias" || fail "apagou stacks-config recente"
[ -e "$B/easystock-velho.dump" ] && [ -e "$B/ez-uploads-data-velho.tar.gz" ] && ok "nao toca prefixo alheio" ||
  fail "a poda do #3603 apagou arquivo de outro prefixo"

# ---------------------------------------------------------------- config e wppconnect
igual "tar de config: so o vigente" "$(printf '%s\n' ./.backup-env ./easystok/.env ./easystok/compose.wppconnect.yaml \
  ./easystok/compose.yaml ./shared/Caddyfile)" "$(tar -tzf "$B/stacks-config-T1.tar.gz" | sort)"
igual "tar de config: conteudo do .env" "SEGREDO=atual" "$(tar -xzOf "$B/stacks-config-T1.tar.gz" ./easystok/.env)"
igual "tar do wppconnect: token" "token-da-sessao" "$(tar -xzOf "$B/wppconnect-tokens-T1.tar.gz" ./casadababa.data.json)"

# ---------------------------------------------------------------- dados dos apps (#3618)
igual "tar dos apps: so as bases e o settings, sem modelo" \
  "$(printf '%s\n' ./casa-estudo/scenarios.sqlite ./fma/captacao.sqlite3 ./fma/settings.json)" \
  "$(tar -tzf "$B/dados-apps-T1.tar.gz" | grep -v '/$' | sort)"
R="$W/restaurado"; mkdir -p "$R"; tar -xzf "$B/dados-apps-T1.tar.gz" -C "$R"
igual "tar dos apps: bases restauram com as linhas, inclusive as do -wal" "7 3" "$(python3 -c 'import sqlite3, sys
print(*[sqlite3.connect(p).execute("select count(*) from t").fetchone()[0] for p in sys.argv[1:]])' \
  "$R/fma/captacao.sqlite3" "$R/casa-estudo/scenarios.sqlite")"

# ---------------------------------------------------------------- restore dos globals num postgres vazio
erros="$(gunzip -c "$B/pg-globals-T1.sql.gz" | docker exec -i "$DST" psql -U postgres -q 2>&1 >/dev/null || true)"
igual "restore: unico erro e o postgres que ja existe" 'ERROR:  role "postgres" already exists' "$erros"
roles='SELECT rolname, rolsuper, rolinherit, rolcreaterole, rolcreatedb, rolcanlogin, rolreplication,
  rolbypassrls, rolconnlimit, rolpassword FROM pg_authid WHERE rolname !~ $$^pg_$$ ORDER BY 1'
membros='SELECT r.rolname, m.rolname FROM pg_auth_members a JOIN pg_roles r ON r.oid=a.roleid
  JOIN pg_roles m ON m.oid=a.member ORDER BY 1, 2'
q() { docker exec "$1" psql -U postgres -Atc "$2"; }
igual "restore: roles, atributos e hash de senha iguais" "$(q "$SRC" "$roles")" "$(q "$DST" "$roles")"
igual "restore: membros iguais" "$(q "$SRC" "$membros")" "$(q "$DST" "$membros")"
igual "restore: easystock entra com a senha do .env" "1" \
  "$(docker exec -e PGPASSWORD=senha-do-env "$DST" psql -h localhost -U easystock -d postgres -Atc 'select 1' 2>&1)"
igual "restore: easystock sem BYPASSRLS (a RLS vale)" "f" "$(q "$DST" "select rolbypassrls from pg_roles where rolname='easystock'")"

# ---------------------------------------------------------------- falha isolada
rm -f "$B"/*T1*
set +e; saida="$(PG_HOST=nao-existe backup_extras T2 2>&1)"; rc=$?; set -e
igual "postgres fora: sai 1" "1" "$rc"
[ ! -e "$B/pg-globals-T2.sql.gz" ] && [ ! -e "$B/pg-globals-T2.sql.gz.tmp" ] && ok "postgres fora: nao deixa arquivo" ||
  fail "postgres fora deixou arquivo"
[ -s "$B/stacks-config-T2.tar.gz" ] && [ -s "$B/wppconnect-tokens-T2.tar.gz" ] && ok "postgres fora: os outros itens seguem" ||
  fail "uma falha derrubou os outros itens" "$saida"

rm -f "$B"/*T2*
set +e; saida="$(WPP_VOL=volume-que-nao-existe-$N backup_extras T3 2>&1)"; rc=$?; set -e
igual "volume ausente: sai 1 e nao grava tar vazio" "1 " "$rc $(ls "$B" | grep wppconnect-tokens-T3 || true)"
igual "volume ausente: nao cria o volume" "" "$(docker volume ls -q | grep "volume-que-nao-existe-$N" || true)"

rm -f "$B"/*T3*
set +e; saida="$(GRUPO_LEITOR=grupo-inexistente backup_extras T4 2>&1)"; rc=$?; set -e
igual "chgrp falha: sai 4 sem nenhum arquivo nem .tmp" "4 " "$rc $(ls "$B" | grep T4 || true)"

mkdir -p "$W/vazio"
set +e; saida="$(STACKS="$W/vazio" backup_extras T5 2>&1)"; rc=$?; set -e
igual "stacks sem config: sai 1 sem tar vazio" "1 " "$rc $(ls "$B" | grep stacks-config-T5 || true)"

set +e; saida="$(CASA_DIR="$W/vazio" backup_extras T6 2>&1)"; rc=$?; set -e
igual "base de app ausente: sai 1 sem tar nem base criada" "1  " \
  "$rc $(ls "$B" | grep dados-apps-T6 || true) $(ls "$W/vazio" || true)"
[ -s "$B/pg-globals-T6.sql.gz" ] && [ -s "$B/stacks-config-T6.tar.gz" ] && [ -s "$B/wppconnect-tokens-T6.tar.gz" ] &&
  ok "base de app ausente: os outros itens seguem" || fail "falha dos apps derrubou os outros itens" "$saida"

# ---------------------------------------------------------------- executado com BACKUP_SO_FUNCOES=1 nao roda o backup
igual "executado so com funcoes: sai 0 sem rodar nada" "0" \
  "$(BACKUP_SO_FUNCOES=1 bash /s/backup-all.sh >/dev/null 2>&1; echo $?)"

# ---------------------------------------------------------------- estatico: extras depois de todos os dumps
ordem="$(grep -nE '^echo "--- ' /s/backup-all.sh | sed 's/:.*"--- / /; s/ ---"//')"
igual "extras rodam por ultimo, antes do inventario" "inventario" \
  "$(echo "$ordem" | awk '/#3603/{getline; print $2}')"

echo; [ "$falhas" = 0 ] && echo "TODOS OK" || { echo "$falhas FALHA(S)"; exit 1; }
