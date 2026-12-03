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

echo "--- inventario ---"
ls -lh /opt/backups

echo "===== fim, falhas=${falhas} ====="
exit "$falhas"
