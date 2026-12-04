# Observabilidade da produção (#2107)

| Camada | O que faz | Onde |
|---|---|---|
| Vigia externo (F1) | UptimeRobot (#3283), a cada 5 min, fora da VPS, testa a API, o console, o site e a loja e avisa o Felipe no app. Conta do Felipe. Teste de disparo: aponte um monitor para uma URL 404 e volte | monitores no UptimeRobot, lista em `scripts/uptime/alvos.txt` |
| OpenObserve (F2) | Guarda por 30 dias os logs, os traces (10% das requisições da API) e as métricas da API, do Web e do Worker | stack `/opt/stacks/observabilidade` |
| Collector OTLP (F2) | Recebe OTLP sem senha na rede `edge`, em `ez-otel:4317`, e repassa ao OpenObserve com autenticação | mesma stack |
| Healthcheck do Worker (F2) | O Worker regrava `/tmp/ez-worker-vivo` a cada 30 s enquanto os loops do motor batem heartbeat. Arquivo com mais de 120 s marca o container como `unhealthy` | override `compose.observabilidade.yaml` |

## Operar

```bash
scripts/deploy/observabilidade-deploy.sh subir      # primeira vez ou atualização da stack
scripts/deploy/observabilidade-deploy.sh ligar      # EasyStok passa a enviar; volta atrás se não ficar saudável
scripts/deploy/observabilidade-deploy.sh status     # containers e quanto chegou na última hora
scripts/deploy/observabilidade-deploy.sh acesso     # túnel e onde está a senha
scripts/deploy/observabilidade-deploy.sh desligar   # EasyStok para de enviar
```

`ligar` acrescenta `compose.observabilidade.yaml` ao `COMPOSE_FILE` do `.env` do EasyStok. Daí em diante o `vps-deploy.sh` já sobe com ele.

## Consultar

Abra a tela pelo túnel (`acesso`). Vá em Logs e escolha o stream `easystok`. Para filtrar por serviço, use `service_name`. A partir do `trace_id` de um log, o trace correspondente abre em Traces.

## Limites

- Nível dos logs que chegam: API, Web e Worker a partir de Information. O `appsettings.Production.json` da API pede `Warning` em `Serilog:MinimumLevel:Default`, mas o `Program.cs` aplica `.MinimumLevel.ControlledBy(diagLevelSwitch)` (nasce em Information) depois de ler a configuração, e esse nível vence o `Default`. Só os `Override` por categoria (`Microsoft`, `System`, EF) seguem valendo, então o Information dos demais, inclusive o log de requisição do Serilog (`UseSerilogRequestLogging`), vai para o OpenObserve. Acompanhe o disco no `status` nas primeiras semanas: o OpenObserve divide a VPS com o Postgres.
- O healthcheck do Worker só fica `healthy` depois do primeiro deploy com o `ArquivoDeVidaService`. Antes disso aparece `unhealthy`, sem efeito: o `ligar` olha se o Worker está rodando e sem reinício. Desde a #2372 o `vps-deploy.sh` exige o Worker `healthy` quando ele tem healthcheck e volta a imagem anterior se ele não ficar `healthy` no prazo (`HEALTH_TIMEOUT`).
- Ainda não há alerta no OpenObserve. Queda é avisada pelo vigia externo (UptimeRobot).
- O redis fica fora do override, porque recriá-lo apaga as sessões.
