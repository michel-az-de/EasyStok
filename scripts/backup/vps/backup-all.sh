#!/usr/bin/env bash
# Backup de tudo que tem estado no VPS. Chamado pelo cron do root, DUAS vezes por dia.
#
# Cobre cinco frentes, e todas sao load-bearing:
#   1. keyring de Data Protection do Hiram. Perde-lo torna segredos de tenant e de provider
#      INDECIFRAVEIS e forca reprovisionamento. E o portao D0.5 do runbook do Levante.
#   2. banco do Hiram (Postgres), que carrega tenants, api keys, outbox e dead-letter.
#   3. bancos colunasdeluz e easystock no shared-postgres.
#   4. banco do Levante (Mongo), que desde o ADR 0008 carrega tambem a MIDIA dos artigos no
#      GridFS. Perde-lo perde as imagens, que nao sao recuperaveis do markdown.
#   5. os TRES keyrings do easystok e o volume de uploads. Adicionados em 2026-08-13, depois de
#      medir que nenhum deles era coberto aqui.
#   6. (#3603) usuarios e permissoes do shared-postgres (pg_dumpall --globals-only): o dump por
#      banco nao leva role, e a RLS do easystock depende da role `easystock`. Leva o hash das
#      senhas, de proposito: o restore devolve as roles com a senha que os .env ja usam.
#   7. (#3603) .env, compose e Caddyfile de cada stack em /opt/stacks, mais o .backup-env.
#   8. (#3603) volume easystok-wppconnect-tokens. O user-data (perfil do Chromium, ~700 MB) fica
#      fora: o puxador copia /opt/backups inteiro todo dia, e perde-lo custa so reescanear o QR.
#   9. (#3618) bases SQLite da FMA (captacao) e do casa-estudo (scenarios), mais o settings.json
#      da FMA. So existiam na VPS. Os modelos em fma/private/models e hf-cache sao baixaveis.
#
# Versionado em scripts/backup/vps/ do EasyStok; runbook em scripts/backup/vps/README.md.
#
# Copia para fora da maquina: a estacao Windows do Felipe puxa /opt/backups todo dia de
# madrugada por SSH (tarefa agendada `PuxarBackupsVPS`). Backup que vive no mesmo disco do dado
# nao sobrevive a perda do disco, entao aquela copia e parte do desenho, nao um extra.
#
# ATENCAO ao conteudo: os tarballs de keyring guardam a chave mestra em TEXTO CLARO (o XML tem
# <masterKey requiresEncryption="true"> sem <encryptedSecret>, porque nao ha XML encryptor
# configurado). Trate /opt/backups como material secreto. Mandar para nuvem de terceiro exige
# cifrar antes; para a estacao do dono, o transporte ja e SSH.
set -uo pipefail

# ---- itens do #3603: funcoes, para o teste chamar sem rodar o backup inteiro ----
DESTINO="${DESTINO:-/opt/backups}"
STACKS="${STACKS:-/opt/stacks}"
PG_HOST="${PG_HOST:-shared-postgres}"
PG_NET="${PG_NET:-edge}"
GRUPO_LEITOR="${GRUPO_LEITOR:-felipe}"   # o scp da estacao roda como felipe
WPP_VOL="${WPP_VOL:-easystok-wppconnect-tokens}"
FMA_DIR="${FMA_DIR:-/opt/stacks/fma/private}"
CASA_DIR="${CASA_DIR:-/opt/stacks/casa-estudo/data}"

# Grava a saida do comando em $1 sem nunca deixar o arquivo legivel por outros: nasce com
# umask 077 num .tmp, so vira o nome final se o comando deu certo e nao saiu vazio, e termina
# 640 root:felipe. Falha apaga o .tmp, para o scp da estacao nunca puxar meio arquivo.
gravar_secreto() {
  local arq="$1"; shift
  # Um .tmp 600 root que sobrasse faria o scp da estacao (felipe) falhar inteiro: toda saida
  # que nao termina no mv apaga o .tmp.
  if ( umask 077; "$@" > "$arq.tmp" ) && [ -s "$arq.tmp" ] &&
     chgrp "$GRUPO_LEITOR" "$arq.tmp" && chmod 640 "$arq.tmp" && mv "$arq.tmp" "$arq"; then
    return 0
  fi
  rm -f "$arq.tmp"
  return 1
}

dump_globals() {
  docker run --rm --network "$PG_NET" -e PGPASSWORD="${PG_SUPER_PASSWORD}" postgres:17 \
    pg_dumpall -h "$PG_HOST" -U postgres --globals-only | gzip
}

# So o vigente: .env.bak*/.env.pre-* sao historico de edicao manual e ficam de fora.
# Sem nenhum arquivo, falha: um tar vazio passaria por backup bom.
tar_config_stacks() {
  local lista
  lista="$(cd "$STACKS" && find . -maxdepth 2 -type f \( -name .backup-env -o -name .env \
      -o -name 'compose*.yaml' -o -name 'compose*.yml' -o -name Caddyfile \) | sort)" || return 1
  [ -n "$lista" ] || return 1
  printf '%s\n' "$lista" | tar -czf - -C "$STACKS" -T -
}

# `docker run -v` com volume inexistente CRIA um vazio e o tar sairia "ok": confere antes.
tar_volume() {
  docker volume inspect "$1" >/dev/null 2>&1 || return 1
  docker run --rm -v "$1":/d:ro alpine:latest tar -czf - -C /d .
}

# SQLite com o app rodando: copia pela API de backup do sqlite, que respeita o WAL e as travas.
# Tar do arquivo aberto poderia pegar a base no meio de uma escrita. Base ausente falha: o
# connect do sqlite criaria uma base vazia e o backup passaria por bom.
# Leitura e escrita de proposito: como root, o sqlite cria -wal/-shm com o dono e o modo da base
# e os apaga no close; com mode=ro eles ficariam para tras.
copiar_sqlite() {
  [ -s "$1" ] || return 1
  python3 -c 'import sqlite3, sys
s = sqlite3.connect(sys.argv[1]); d = sqlite3.connect(sys.argv[2])
s.backup(d); d.close(); s.close()' "$1" "$2"
}

tar_dados_apps() {
  local w r=1
  w="$(mktemp -d)" || return 1
  if mkdir -p "$w/fma" "$w/casa-estudo" &&
     copiar_sqlite "$FMA_DIR/captacao.sqlite3" "$w/fma/captacao.sqlite3" &&
     cp -p "$FMA_DIR/settings.json" "$w/fma/" &&
     copiar_sqlite "$CASA_DIR/scenarios.sqlite" "$w/casa-estudo/scenarios.sqlite"; then
    tar -czf - -C "$w" .; r=$?
  fi
  rm -rf "$w"
  return "$r"
}

backup_extras() {   # $1 = carimbo
  local f=0
  gravar_secreto "$DESTINO/pg-globals-$1.sql.gz" dump_globals && echo "pg-globals ok" ||
    { echo "pg-globals FALHOU"; f=$((f + 1)); }
  gravar_secreto "$DESTINO/stacks-config-$1.tar.gz" tar_config_stacks && echo "stacks-config ok" ||
    { echo "stacks-config FALHOU"; f=$((f + 1)); }
  gravar_secreto "$DESTINO/wppconnect-tokens-$1.tar.gz" tar_volume "$WPP_VOL" &&
    echo "wppconnect-tokens ok" || { echo "wppconnect-tokens FALHOU"; f=$((f + 1)); }
  gravar_secreto "$DESTINO/dados-apps-$1.tar.gz" tar_dados_apps && echo "dados-apps ok" ||
    { echo "dados-apps FALHOU"; f=$((f + 1)); }
  # Prefixos proprios, sem colidir com easystock-*, colunasdeluz-*, ez-*, hiram-* e levante-*.
  find "$DESTINO" -maxdepth 1 -type f \( -name 'pg-globals-*' -o -name 'stacks-config-*' \
    -o -name 'wppconnect-tokens-*' -o -name 'dados-apps-*' \) -mtime "+${RETENTION_DAYS}" -delete 2>/dev/null || true
  return "$f"
}

# shellcheck disable=SC2317
if [ "${BACKUP_SO_FUNCOES:-0}" = 1 ]; then return 0 2>/dev/null || exit 0; fi

# Retencao unica para todo mundo, inclusive os sub-scripts, que por default usariam 14 dias.
# Com duas execucoes por dia, 5 dias guardam cerca de 10 conjuntos.
export RETENTION_DAYS=5

LOG=/var/log/backup-all.log
exec >> "$LOG" 2>&1
echo "===== $(date -u +%Y-%m-%dT%H:%M:%SZ) inicio ====="

falhas=0

echo "--- hiram (postgres + keyring) ---"
if PGHOST=shared-postgres PGUSER=hiram PGPASSWORD="${HIRAM_DB_PASSWORD}" \
   BACKUP_DIR=/opt/backups KEYRING_DIR=/keyring \
   docker run --rm --network edge \
     -e PGHOST -e PGUSER -e PGPASSWORD -e BACKUP_DIR=/backups -e KEYRING_DIR=/keyring \
     -e RETENTION_DAYS \
     -v hiram_keyring:/keyring:ro -v /opt/backups:/backups \
     -v /opt/stacks/hiram/dr/hiram-backup.sh:/b.sh:ro \
     --entrypoint bash postgres:17 /b.sh; then
  echo "hiram ok"
else
  echo "hiram FALHOU"
  falhas=$((falhas + 1))
fi

echo "--- demais databases do shared-postgres ---"
# O hiram-backup.sh so dumpa a database `hiram`, porque no repositorio dele o Postgres e dele.
# Aqui o servidor e compartilhado, entao as outras databases precisam de dump proprio, senao o
# backup cobre um terco do estado e parece cobrir tudo.
stamp_pg="$(date -u +%Y%m%dT%H%M%SZ)"
for banco in colunasdeluz easystock; do
  if docker run --rm --network edge \
      -e PGPASSWORD="${PG_SUPER_PASSWORD}" \
      -v /opt/backups:/backups \
      postgres:17 \
      pg_dump -h shared-postgres -U postgres --dbname="$banco" --format=custom \
              --file="/backups/${banco}-${stamp_pg}.dump"; then
    echo "$banco ok"
  else
    echo "$banco FALHOU"
    falhas=$((falhas + 1))
  fi
done
# Os parenteses sao load-bearing. Sem eles o `-o` do find tem precedencia menor que o `-a`
# implicito, e a expressao vira "(-name colunasdeluz-*) OU (-name easystock-* -a ... -a -delete)":
# o -delete so alcanca o segundo nome. Medido em 2026-08-13, era esse o caso, e por isso os dumps
# do colunasdeluz nunca eram apagados enquanto os do easystock eram.
find /opt/backups \( -name 'colunasdeluz-*' -o -name 'easystock-*' \) \
  -type f -mtime "+${RETENTION_DAYS}" -delete 2>/dev/null || true

echo "--- levante (mongo) ---"
if MONGO_PASSWORD="${MONGO_LEVANTE_PASSWORD}" /opt/stacks/levante/mongo-backup.sh; then
  echo "levante ok"
else
  echo "levante FALHOU"
  falhas=$((falhas + 1))
fi

echo "--- easystok (keyrings de Data Protection + uploads) ---"
# Sao TRES keyrings, nao um: Web, Admin e API tem ApplicationName distintos, logo chaves proprias
# e nao intercambiaveis. O da API e o mais critico, porque e o que o NfeCertificadoA1Service usa
# para cifrar certificado digital A1 de NFe; ate 2026-08-13 a API nem volume tinha, e a chave
# morria a cada recriacao do container.
#
# O prefixo aqui e `ez-` de proposito, e nao `easystok-`: os dumps de banco ja usam `easystock-`
# (com c), e dois prefixos diferindo por uma letra no meio sao um convite a apagar a coisa errada
# num glob futuro.
stamp_ez="$(date -u +%Y%m%dT%H%M%SZ)"
for vol in dataprotection-web-keys dataprotection-admin-keys dataprotection-api-keys uploads-data; do
  if docker run --rm \
       -v "easystok_${vol}":/d:ro -v /opt/backups:/backups \
       alpine:latest \
       tar -czf "/backups/ez-${vol}-${stamp_ez}.tar.gz" -C /d .; then
    echo "$vol ok"
  else
    echo "$vol FALHOU"
    falhas=$((falhas + 1))
  fi
done
find /opt/backups -name 'ez-*' -type f -mtime "+${RETENTION_DAYS}" -delete 2>/dev/null || true

echo "--- globals do postgres, config das stacks, token do wppconnect, dados dos apps (#3603, #3618) ---"
# Por ultimo de proposito: falha aqui soma em `falhas`, mas nao impede nenhum dump acima.
backup_extras "$(date -u +%Y%m%dT%H%M%SZ)"
falhas=$((falhas + $?))

echo "--- inventario ---"
ls -lh /opt/backups

echo "===== fim, falhas=${falhas} ====="
exit "$falhas"
