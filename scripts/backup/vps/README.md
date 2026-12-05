# Backup local da VPS (`/opt/backups`)

É o backup que roda hoje. O restic para o Google Drive (`scripts/backup/backup.sh`, E3, #2977)
foi escrito e testado, mas nunca instalado na VPS.

| Peça | Onde roda | O que faz |
|---|---|---|
| `cron.d-backup-all` | `/etc/cron.d/backup-all` (root) | chama o script às 03:15 e 15:15 UTC, com as senhas de `/opt/stacks/.backup-env` |
| `backup-all.sh` | `/opt/stacks/backup-all.sh` | grava dumps e tarballs em `/opt/backups`, retenção de 5 dias, log em `/var/log/backup-all.log` |
| `PuxarBackupsVPS` | estação, 04:00 BRT | `scp` de `/opt/backups/*` para `C:\backups\vps` |
| `BackupHD-D` | estação, 05:30 BRT | restic cifrado de `C:\backups\vps` no HD D: |

Itens com segredo em claro (`ez-dataprotection-*`, `hiram-keyring-*`, `pg-globals-*`,
`stacks-config-*`, `wppconnect-tokens-*`, `dados-apps-*`): os do #3603 e do #3618 nascem 640
`root:felipe`, para o `scp` da estação ler e os demais usuários não.

`dados-apps-*` (#3618) leva as bases SQLite da FMA (`captacao.sqlite3`) e do casa-estudo
(`scenarios.sqlite`), copiadas pela API de backup do sqlite com o app rodando, e o `settings.json`
da FMA. Os modelos de `fma/private` ficam fora: são baixáveis. Restaurar: `tar -xzf` e copiar a
base para a pasta do app com o container parado.

## Instalar uma versão nova

Fora das janelas de 03:15 e 15:15 UTC. O bash lê o script aos poucos, então nunca sobrescreva
no lugar: copie para um temporário e troque com `mv`.

```bash
scp scripts/backup/vps/backup-all.sh felipe@VPS:/opt/stacks/backup-all.sh.novo
ssh felipe@VPS 'cd /opt/stacks && cp -p backup-all.sh backup-all.sh.pre-<issue> \
  && chmod 755 backup-all.sh.novo && mv backup-all.sh.novo backup-all.sh'
```

Rollback: `mv /opt/stacks/backup-all.sh.pre-<issue> /opt/stacks/backup-all.sh`.

## Restaurar os globals do Postgres

Antes de restaurar os dumps por banco, num `shared-postgres` novo:

```bash
gunzip -c pg-globals-<carimbo>.sql.gz | docker exec -i shared-postgres psql -U postgres
```

O único erro esperado é `role "postgres" already exists`. As roles voltam com o mesmo hash de
senha, então os `.env` das stacks continuam valendo. Depois, `pg_restore` de cada dump.

## Testes

`bash scripts/backup/vps/backup-all.test.sh` (precisa de docker). Restaura os globals num
postgres:17 vazio e compara roles, senhas e membros; confere permissão, retenção e falha isolada.
