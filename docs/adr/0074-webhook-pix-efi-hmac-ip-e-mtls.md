# ADR-0074 · Webhook do Pix da Efí: hmac da URL e IP na aplicação, mTLS no proxy

- Status: Aceito
- Data: 2026-12-14
- Decisor: Felipe ("sim aprovado" para a opção 3A em 14/12/2026: Pix da Efí pronto e desligado, prova no sandbox em issue própria)
- Relacionados: issues #3784, #3828, #3759, #2743

## Contexto

O webhook exigia os cabeçalhos `X-Efi-Signature` e `X-Efi-Timestamp`, que a Efí não envia. A documentação dela
(dev.efipay.com.br, páginas de webhooks e credenciais, lidas em 14/12/2026) descreve outra coisa:

- mTLS: a Efí apresenta o certificado dela e o servidor confere contra a cadeia pública da Efí;
- camadas extras recomendadas: o IP de origem, `34.193.116.226`, e um `hmac` inventado por nós na URL cadastrada;
- a URL cadastrada recebe `/pix` no fim, a menos que termine em `&ignorar=`;
- o corpo traz `pix[]` com `txid` e `valor`, sem assinatura.

Havia duas entradas para a Efí, `POST /api/webhooks/pix` e o genérico `POST /api/webhooks/EfiPix`, com duas leituras do
mesmo segredo. As duas usavam o `valor` do corpo para dar baixa.

## Decisão

1. **Uma entrada.** A Efí entra só por `POST /api/webhooks/pix`. O endpoint genérico deixa de conhecê-la (404): o
   `EfiPixSignatureValidator` saiu e o `EfiPixWebhookProcessor` é usado só por essa entrada.
2. **Credencial na aplicação.** A chamada precisa do `hmac` da URL igual a `Efi:WebhookHmac`, comparado em tempo
   constante, e do IP de origem em `Efi:WebhookIps` (padrão `34.193.116.226`). Faltou um dos dois, 401, em qualquer
   ambiente. Sem `Efi:WebhookHmac` configurado, tudo é recusado; com o módulo Efí configurado e `Sandbox=false`, a API
   nem sobe sem ele.
3. **O corpo não é fonte de valor.** A conciliação consulta a cobrança na Efí pelo txid (`GET /v2/cob/{txid}`) e usa o
   valor e a data de lá.
4. **mTLS no proxy.** O proxy da VPS confere o certificado da Efí num host próprio do webhook, com a cadeia da Efí. Liga
   junto com a prova no sandbox (#3828), antes de o Pix entrar em produção.
5. **URL cadastrada:** `https://<host do webhook>/api/webhooks/pix?hmac=<Efi:WebhookHmac>&ignorar=`.

## Consequências

- O `hmac` vai na URL e pode aparecer em log de proxy. Sozinho ele não basta: o IP e o mTLS cobrem esse vazamento.
- O IP vale porque a API não publica porta: o tráfego de fora chega pelo Caddy compartilhado, que por padrão troca o
  `X-Forwarded-For` do cliente pelo IP de quem conectou, e a API só aceita esse cabeçalho vindo de rede privada, uma
  posição só. Se o Caddyfile passar a confiar em outro proxy ou repassar o cabeçalho do cliente, o IP deixa de valer:
  conferir isso na VPS, e tirar o `hmac` do log de acesso, faz parte da #3828.
- A remoção que a Efí não confirma, ou que encontra o Pix já pago, vira aviso à operação com o txid: o webhook de um
  QR que saiu da conta não acha parcela.
- Trocar o `hmac` exige cadastrar o webhook de novo na Efí.
- Uma notificação forjada com a credencial certa não cria dinheiro: o valor vem da Efí e a baixa é idempotente por txid.
- O Pix da Efí segue desligado até o aceite da #3828.
