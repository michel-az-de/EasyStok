# Contrato: Pix dinâmico do site (#3692, casa-da-baba#239)

`POST /api/storefront/{slug}/pedidos/{pedidoId}/pix` (rate limit `public-post`).

## Corpo e posse

`{ "t": "<token de acompanhamento>" }`, opcional.

- Com `t`: token válido para o `pedidoId` e pedido guest do storefront.
- Sem `t`: cookie `__Host-cdb_session` válido e pedido do cliente.
- Token inválido e pedido alheio dão o mesmo `404` ("Pedido não encontrado."). Sem `t` e sem sessão: `401`.

## Respostas

| Status | Quando | Corpo |
|---|---|---|
| 200 | Pix gerado (`Cache-Control: no-store`) | `{ copiaECola, qrCodeBase64, expiraEm, valor }` (`qrCodeBase64` é PNG) |
| 404 | storefront inativo, token inválido ou pedido alheio | `ApiErrorResponse` |
| 409 | pedido fora de `aguardando_pagamento` ou sem cobrança online pendente e não vencida | ProblemDetails, `code = PEDIDO_SEM_PIX` |
| 503 | Mercado Pago fora, timeout de 5 s, não configurado ou resposta sem QR | ProblemDetails, `code = MP_UNAVAILABLE` |

## Prazo

O MP exige `date_of_expiration` de 30 min a 30 dias à frente e a cobrança nasce com 30 min. Na primeira chamada a
cobrança é prorrogada para `agora + 31 min` (truncado a segundos), só depois do sucesso no MP. Nas chamadas seguintes o
prazo é o `ExpiraEm` da cobrança, com o mesmo corpo e a mesma chave `X-Idempotency-Key = pix-{cobrancaId}`, então o MP
devolve o mesmo pagamento. Falha no MP não grava nada. Sem migração.

## Baixa

Nada novo: o webhook `payment` confirma qualquer pagamento cujo `external_reference` é o `PedidoId`
(`ConfirmarPagamentoPedidoUseCase` confere valor e `collector_id`). Pix vencido chega `cancelled/expired` e só grava o
motivo na cobrança.

## E-mail sintético

O MP exige `payer.email` e o guest não tem. O client monta `pedido-{8 hex do pedido}@{MercadoPago:DominioEmailPagadorPix}`
(padrão `casadababa.com.br`) quando o comando vem sem e-mail. Não é um endereço real: nada é enviado para ele.

## Fallback do site

Em `409` ou `503` o site mostra o link de pagamento do Mercado Pago (`linkPagamento` da cobrança do pedido), que continua
válido. O QR e o copia-e-cola não vão para log.
