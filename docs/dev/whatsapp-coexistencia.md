# WhatsApp por coexistência (Embedded Signup v4)

Issue #1417. O número da loja continua no app **WhatsApp Business** do celular e passa a falar
também pela Cloud API. O EasyStok recebe as mensagens dos clientes, o agente responde, e o que a
loja escreve pelo celular aparece na conversa como mensagem de saída da dona.

## Fluxo

```
Console (Gestão › Entregas e integrações › WhatsApp)
  GET  /api/integracoes/whatsapp/coexistencia/config   → appId, configId, graphVersion, habilitado
  FB.login(config_id, response_type=code, extras={})    → code (vale ~30 s)
  postMessage WA_EMBEDDED_SIGNUP (FINISH...)            → waba_id, phone_number_id
  POST /api/integracoes/whatsapp/coexistencia           { code, wabaId, phoneNumberId }

API
  1. oauth/access_token (client_id + client_secret + code) → business token
  2. POST {waba}/subscribed_apps
  3. GET  {phone}?fields=display_phone_number,verified_name,is_on_biz_app,platform_type
  4. vincula o phone_number_id à empresa (outra empresa ou número de plataforma: 409)
  5. grava o token cifrado em credencial_integracao (provider meta-whatsapp)
  6. POST {phone}/smb_app_data  sync_type=smb_app_state_sync (contatos; history não é pedido)
```

Respostas: 400 quando a Meta recusa o `code` (refazer o fluxo), 502 quando recusa os passos 2 e 3,
409 no conflito de número. `is_on_biz_app` diferente de `true` conecta, mas o console avisa.
Sincronização recusada não derruba a conexão. O `/register` não é chamado: não se aplica à
coexistência.

Depois de conectado, envio, "marcar como lida" e download de mídia da empresa usam o token dela.
Empresa sem credencial segue no token global (`Notifications:WhatsApp:Meta:AccessToken`). O número
de plataforma (N6) continua sempre no global.

## Na Meta (painel, fora do código)

1. **Tech Provider** aprovado para o app (Business Settings › app › WhatsApp).
2. **Advanced Access** em `whatsapp_business_management` e `whatsapp_business_messaging`.
3. **Facebook Login for Business › Configurations › Create**, variante **WhatsApp Embedded Signup**,
   versão **v4** (v2 e v3 saem do ar em 15/10/2026). Copie o **Configuration ID** da lista: é o
   `EmbeddedSignupConfigId`.
4. Em Facebook Login for Business › Settings: domínio do console (`app.easystok.online`) em
   *Allowed Domains for the JavaScript SDK* e *Login with the JavaScript SDK* ligado.
5. **Webhook** do app (Callback já usado pelo atendimento: `/api/webhooks/whatsapp`), campos
   assinados: `messages`, `smb_message_echoes`, `history`, `smb_app_state_sync` e `account_update`.
6. No celular da loja: **WhatsApp Business 2.24.17 ou mais novo**.

## Variáveis

| Configuração | Variável de ambiente | Observação |
|---|---|---|
| `Notifications:WhatsApp:Meta:AppId` | `Notifications__WhatsApp__Meta__AppId` | público; id do app (897859909924304) |
| `Notifications:WhatsApp:Meta:EmbeddedSignupConfigId` | `Notifications__WhatsApp__Meta__EmbeddedSignupConfigId` | público; do passo 3 |
| `Notifications:WhatsApp:Meta:AppSecret` | `Notifications__WhatsApp__Meta__AppSecret` | já existe (assinatura do webhook); também troca o `code` |
| `Crypto:CurrentKekId` e `Crypto:Keks:<id>` | `Crypto__CurrentKekId` e `Crypto__Keks__<id>` | KEK de 32 bytes em Base64; sem ela o token não é gravado |

`habilitado` no `/config` só fica `true` com AppId, ConfigId e AppSecret preenchidos. Na VPS, o
compose é o de `/opt/stacks/easystok` (não o do repositório): acrescente no serviço da API, com os
valores no `.env` (nunca pelo chat):

```yaml
      Notifications__WhatsApp__Meta__AppId: "${EZ_META_APP_ID}"
      Notifications__WhatsApp__Meta__EmbeddedSignupConfigId: "${EZ_META_EMBEDDED_SIGNUP_CONFIG_ID}"
```

## Limites

- **20 mensagens por segundo** por número em coexistência.
- **Sem grupos**: só conversas individuais passam pela API.
- **Sincronização em até 24 h** depois da conexão; perdeu o prazo, refaça o Embedded Signup.
- **O histórico anterior não é importado.** A conexão só pede `smb_app_state_sync` (contatos); o
  `history` (até 180 dias) não é pedido porque ainda não há importação, e a janela de 24 h para
  pedi-lo se perde. Para importar o histórico depois, será preciso reconectar o número.
- Os webhooks `history` e `smb_app_state_sync` são aceitos com 200 e só contados no log.
- Mídia que a loja manda pelo celular entra com o tipo e um aviso, sem baixar o arquivo.

## Desfazer

Admin › Tenants › WhatsApp desvincula o número (o webhook deixa de rotear para a empresa). Sem
número vinculado o envio da empresa é recusado antes da Meta, com ou sem token gravado.

## Ponte provisória WPPConnect (#2071)

Alternativa por WhatsApp Web enquanto a habilitação da Meta está pendente. Não é uma conexão
oficial e pode sofrer desconexão ou bloqueio. O aceite de envio, recebimento, mídia e reconexão
exige teste com um número real; testes HTTP com respostas controladas não substituem esse aceite.

O console oferece **Configurações › Canais › Conexão provisória por QR**. A sessão tem nome
`ez-{EmpresaId:N}`; o token é cifrado no cofre existente, provider `wppconnect`. Nenhum token
ou segredo do servidor é devolvido ao navegador. A conexão Meta e suas credenciais permanecem
preservadas. Com o piloto habilitado, empresa sem sessão nem Meta real recebe erro ao enviar,
em vez de sucesso do stub.

### Configuração

Use `docker-compose.wppconnect.yml` como sobreposição de `docker-compose.local.yml`, com
`WPP_SECRET_KEY` e `WPP_WEBHOOK_TOKEN` aleatórios e `WPP_PUBLIC_FILES_URL` com a URL HTTP(S)
dos arquivos (incluindo `/files`) no arquivo de ambiente fora do Git. O token
do webhook deve ter pelo menos 16 caracteres. O cofre também exige a KEK já documentada acima.

```powershell
docker compose --env-file .env.local -f docker-compose.local.yml -f docker-compose.wppconnect.yml up -d --build
```

O servidor está fixado em `2.10.81`, com digest no compose (#2824). Não use `latest` nem
subir de versão sem conferir a data: em 15 e 16/11/2026 saíram releases maliciosas no npm
(`@wppconnect/server` 2.10.82 e `@wppconnect-team/wppconnect` 2.4.1) que roubam `.env` e
sessões. A 2.10.81 foi publicada em 13/11/2026. A porta 21465 não é publicada:
somente a API acessa o gateway na rede Docker. Volumes de `tokens` e `userDataDir` preservam
o vínculo no reinício. O pré-carregador `scripts/wppconnect/configurar.cjs` desliga a mídia
inline, recupera mensagens não lidas na partida e mantém a sessão de QR disponível para leitura.
O compose substitui o `entrypoint` da imagem: mudar apenas `command` não carrega essa configuração.
Um `flock` exclusivo protege o volume; antes de iniciar o Chromium, são removidos somente os
três links `Singleton*` dos perfis `ez-*` deixados pelo contêiner anterior. O perfil e as chaves
não são apagados. Não compartilhar esse volume com processos fora desse entrypoint.
Mensagens anteriores ao início da captura são ignoradas para não responder ao histórico da loja.

Em outro ambiente, configure na API:

- `Atendimento__WppConnect__Habilitado=true`;
- `Atendimento__WppConnect__BaseUrl=http://wppconnect:21465/`;
- `Atendimento__WppConnect__SecretKey` e `Atendimento__WppConnect__WebhookToken`;
- no gateway, `WEBHOOK_URL=http://api:8080/api/webhooks/wppconnect`, sem segredo na URL, e
  `WPP_WEBHOOK_TOKEN=<mesmo-token>`: o preload assina o corpo com HMAC sha512 em `X-Webhook-Hmac` e
  não sobe sem a chave (#3097);
- `Atendimento__WppConnect__AceitarTokenNaQuery` (padrão `false` desde o #3607) religa o antigo
  `?token=` só em emergência; cada uso registra um Warning. O token da URL é o próprio segredo do
  HMAC e fica em log de proxy: com a flag ligada, troque o segredo depois;
- `FileStorage__PublicBaseUrl` com URL HTTP(S) dos arquivos que o gateway consiga acessar,
  incluindo `/files` para o storage local. Não usar somente a raiz do host.

Não publicar o segredo no terminal, no log nem em URL acessível ao usuário. O cliente HTTP
desliga seus loggers porque a geração de token do WPPConnect inclui o segredo no caminho.
O enriquecedor de telemetria também reduz essa chamada à origem, sem sessão nem segredo.

### Contratos e validação

- `GET/POST/DELETE /api/integracoes/whatsapp/wppconnect`: estado, iniciar e desvincular;
- `POST /api/integracoes/whatsapp/wppconnect/reconectar`: fecha sem logout e reinicia;
  durante a geração/leitura do QR, apenas atualiza o estado para não abandonar o navegador
  ainda em inicialização;
- `POST /api/webhooks/wppconnect`: callback do gateway, autenticado pelo HMAC em `X-Webhook-Hmac`. A sessão é
  conferida com a credencial cifrada antes de processar conteúdo.

O preload fixa somente `--no-sandbox` e `--disable-dev-shm-usage`, sem desabilitar TLS ou isolamento de origem. Callbacks
HTTP 429/5xx são repetidos até cinco tentativas com espera exponencial limitada a 60 segundos;
erros permanentes e endpoints de envio não recebem esse retry.

O estado conectado exige confirmação do cliente WhatsApp; o QR residual do gateway é retirado
da resposta e da tela após essa confirmação.

Envio retorna identificador real; resposta sem id ou falha do servidor não é sucesso. Não há
retry automático de envio. Recebimento reutiliza idempotência, histórico, eventos do console
e a fila de mídia do atendimento. A mídia é baixada pela sessão autenticada, com limite de
resposta de 30 MB no transporte e os limites existentes do armazenamento. LID é resolvido
pelo gateway antes de tratar o contato como telefone. Grupos e broadcasts são ignorados.

Para liberar: parear pelo menu **Aparelhos conectados** do WhatsApp Business, conferir o
número conectado, receber e responder texto, imagem e áudio pelo console, verificar o conteúdo
no aparelho destinatário e repetir após reiniciar o gateway. Conferir que mensagens já gravadas
não duplicam e que uma segunda empresa não acessa a sessão nem os anexos da primeira.

### VPS

O compose local não é o compose de produção. A preparação específica fica em
`scripts/deploy/wppconnect/compose.yaml`, para sobrepor os arquivos existentes em
`/opt/stacks/easystok`. API e Worker entram também na rede `whatsapp`; o gateway fica apenas
nessa rede, sem porta pública. Os volumes nomeados conservam perfil e tokens, e o Docker
reinicia o processo. Isso não recupera um vínculo revogado pelo WhatsApp.

Após homologar, copiar o fragmento para `compose.wppconnect.yaml` na stack e o preload para
`wppconnect/configurar.cjs`. Definir `WPP_SECRET_KEY` e `WPP_WEBHOOK_TOKEN` no `.env` protegido
da VPS. Preservar a URL pública de arquivos que API e Worker já usam. Configurar
`COMPOSE_FILE=compose.yaml:compose.override.yaml:compose.wppconnect.yaml` nesse `.env` para
o deploy canônico continuar carregando a integração. Conferir o compose mesclado antes de
subir o serviço. A ativação depende de texto, imagem, áudio e reconexão reais aprovados;
`/healthz` do gateway confirma o processo HTTP, não a sessão WhatsApp.

Para mover um vínculo já autenticado para a VPS, criar primeiro a credencial da empresa pelo
console. Fechar a sessão de origem sem logout e parar o gateway antes de copiar o perfil do
Chromium para o nome de sessão do destino, com ambos parados e backup preservado. Não copiar
o token de acesso do servidor antigo. Proteger o arquivo de transferência como credencial,
nunca versioná-lo e manter só uma instância ativa desse perfil. Após iniciar, conferir o número
real e a conexão, além de uma mensagem nova; a cópia do perfil sozinha não comprova operação.

### Limites do piloto

- A interface e o domínio conservam a janela de atendimento existente. Modelos da Meta não
  são enviados pelo WPPConnect; botões saem como opções em texto.
- Desde a #2915 (`onSelfMessage=true`), a resposta digitada no celular da loja entra na conversa como saída da
  dona. O eco do envio do próprio EasyStok (console, aviso, cobrança, programada) se une à linha do envio pelo id e
  fica com o autor dele (#3778, #3815, #3838). Limites: eco de mídia vira aviso de texto; eco para contato cujo LID
  a ponte não resolve é descartado (motivo `eco_sem_destino`), e essa resposta não aparece no portal; a nota que a
  loja manda para o próprio número também é descartada. Regra (#2915, item 7): com conversa aberta para o telefone, o
  eco grava sempre, mesmo sem cadastro. Sem conversa aberta, o eco só abre ou reabre conversa para telefone com
  cadastro, consultado só para leitura; número sem cadastro é descartado com o motivo `eco_sem_cliente`, sem criar
  cliente, lead, conversa ou mensagem, e o log traz o telefone mascarado. Custo: a resposta da loja a número novo sem
  conversa aberta não entra no histórico; a conversa abre quando esse contato escreve. Cliente cadastrado sem conversa
  aberta abre ou reabre a conversa com a fala da dona; telefone compartilhado ou recusado segue para conferência, como antes.
- Não há importação do histórico anterior, grupos, campanhas ou garantia contra bloqueio.
- Remover o vínculo pela tela faz logout e desativa somente a credencial WPPConnect da empresa;
  o próximo envio usa Meta quando ela estiver configurada. Sem Meta real, o envio é recusado.

### Ligar ou desligar o eco do celular (#2915)

O preload é lido na partida do processo e o deploy não recria a ponte (`verifica_ponte` só confere). Ordem
obrigatória: a API com o descarte do eco sem destino (#2118 I2) tem de estar em produção ANTES de a ponte subir com
`onSelfMessage=true`; na ordem inversa, eco com LID volta a abrir conversa e lead com o número da loja. Recriar a
ponte exige GO do Felipe; os volumes `easystok-wppconnect-tokens` e `easystok-wppconnect-user-data` ficam, então não
deve pedir QR.

1. No checkout principal, com o `master` que contém a #2915:

   ```powershell
   scp scripts/wppconnect/configurar.cjs hostinger:/tmp/configurar.cjs
   ```

2. Na VPS (`ssh hostinger`), guarde o arquivo e o log atuais e confira a diferença. Só podem mudar
   `onSelfMessage` e `ecoDoCelular`:

   ```bash
   cd /opt/stacks/easystok
   diff wppconnect/configurar.cjs /tmp/configurar.cjs
   cp -p wppconnect/configurar.cjs wppconnect/configurar.cjs.antes-2915
   docker logs --timestamps easystok-wppconnect-1 > /tmp/wpp-antes-2915.log 2>&1
   ```

3. Troque o arquivo e recrie só a ponte, sob a trava do deploy:

   ```bash
   cp /tmp/configurar.cjs wppconnect/configurar.cjs
   docker compose config -q
   flock -n /tmp/easystok-deploy.lock docker compose up -d --no-deps --force-recreate wppconnect
   ```

4. Aceite em até 5 minutos:

   ```bash
   docker inspect -f '{{.State.Status}} {{.State.Health.Status}}' easystok-wppconnect-1
   docker logs --since 10m easystok-wppconnect-1 2>&1 | grep -E 'configuração carregada|Started Session'
   docker logs --since 10m easystok-wppconnect-1 2>&1 | grep -ciE 'notLogged|Waiting for QRCode|qrcode'
   ```

   Esperado: `running healthy`; a linha de configuração com `"ecoDoCelular":true` e `Started Session`; contagem `0`
   na terceira. No console, **Configurações › Canais › Conexão provisória por QR** segue conectada. Prova funcional, do
   Felipe e com número de teste: uma resposta digitada no celular aparece na conversa como saída da dona, e uma
   mensagem enviada pelo console aparece uma vez só (sem a mesma fala repetida como dona).

5. Rollback (QR pedido, ponte sem `healthy` ou mensagem duplicada): salve o log e volte o arquivo anterior.

   ```bash
   cd /opt/stacks/easystok
   docker logs --timestamps easystok-wppconnect-1 > /tmp/wpp-depois-2915.log 2>&1
   cp -p wppconnect/configurar.cjs.antes-2915 wppconnect/configurar.cjs
   flock -n /tmp/easystok-deploy.lock docker compose up -d --no-deps --force-recreate wppconnect
   ```

   O arquivo anterior tem `onSelfMessage = false`. Repita o passo 4 (sem `ecoDoCelular`).

### Mídia e contexto do agente

Os identificadores WPP são convertidos em nomes `wpp-<SHA256>` para o armazenamento aceitar
os caracteres do identificador original. Anexos recebidos de WhatsApp e e-mail exigem o endpoint
autenticado da conversa; o servidor público de arquivos só libera, no atendimento, os nomes
GUID no formato D gerados para envio. Os áudios validados pelo chat podem ser publicados, e
Ogg é servido como `audio/ogg` para o gateway reconhecer a nota de voz.

O agente recebe cada entrada identificada como nova ou histórica, com data em Brasília. Um
pedido vinculado é uma referência para consultar, não comprovação de que continua em andamento.
As instruções usam legenda, transcrição e contexto antes de pedir detalhes sobre anexos;
consultas de leitura são executadas pelas ferramentas existentes. A ausência de interpretação
visual não deve provocar pedidos genéricos repetidos para reescrever a conversa. Não há visão
computacional neste canal. Encerramento sem pendência envia uma despedida curta uma vez;
perguntas pendentes e pedidos continuam sujeitos às guardas existentes.

### Risco da conta e atendimento automático

A avaliação é qualitativa: **risco elevado pelo impacto de perder acesso à conta e pelo uso de
automação não oficial**. A probabilidade por número não é mensurável com os dados disponíveis;
volume pequeno e um teste bem-sucedido não permitem estimar uma porcentagem de banimento.
O WhatsApp informa que automação não autorizada pode causar bloqueio e que uma restrição pode
afetar aparelhos vinculados ([uso responsável](https://faq.whatsapp.com/361005896189245/?eea=0&locale=en_US),
[contas restritas](https://faq.whatsapp.com/717472490411581/?cms_platform=web)).

Manter atendimento reativo às mensagens do cliente, opt-out, repasse humano e idempotência.
O envio não recebe retry cego após resultado incerto; a retomada do webhook é limitada.
Esses controles reduzem erros e mensagens indesejadas, mas não eliminam o risco da conexão.
Migrar para a integração oficial quando liberada.

O automático é configurado por empresa em **Atendimento → Horários e mensagens → Atendimento
automático**, com tom, sugestões, saudações e SLA. A fila do agente roda na API; verificar o
provedor de IA dessa API. Preservar o fechamento manual e os horários da loja. Conversas já
assumidas pela equipe só voltam ao agente após liberação explícita no chat.
