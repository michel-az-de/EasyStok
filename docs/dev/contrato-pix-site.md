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
| 429 | rate limit `public-post` excedido | resposta do limitador global |
| 503 | Mercado Pago fora, timeout de 5 s, não configurado ou resposta sem QR | ProblemDetails, `code = MP_UNAVAILABLE` |

## Prazo

O MP exige `date_of_expiration` de 30 min a 30 dias à frente e a cobrança nasce com 30 min. O prazo é determinístico:
`CriadaEm` (truncado a segundos) + 30 min de validade + 31 min, sempre pelo menos 30 min à frente na primeira chamada.
Na primeira chamada a cobrança é prorrogada até ele (só depois do sucesso no MP) e a preferência do Checkout Pro
(`ReferenciaExterna`) é estendida ao mesmo prazo por `ExpirarPreferenciaAsync` depois do commit real, best effort: a
falha só loga. Toda chamada manda o mesmo corpo e a mesma chave `X-Idempotency-Key = pix-{cobrancaId}`. Depois de uma
prorrogação bem-sucedida, a chamada seguinte reusa o prazo e depende de o MP devolver a resposta guardada para essa
chave; se ele revalidar, a chamada vira 503 e o site cai no link. Falha no MP não grava nada. Sem migração.

## Baixa

Nada novo: o webhook `payment` confirma qualquer pagamento cujo `external_reference` é o `PedidoId`
(`ConfirmarPagamentoPedidoUseCase` confere valor e `collector_id`). Pix vencido chega `cancelled/expired` e só grava o
motivo na cobrança.

## Pix não é cancelado no MP

O id do pagamento Pix (`v1/payments`) não é guardado, então cancelar o QR no MP no cancelamento, na reemissão por valor
ou na troca de forma fica para a issue #3694. Consequências aceitas: pagamento tardio em
pedido cancelado cai no estorno automático existente; pagamento com valor antigo cai no registro a menor.

## E-mail sintético

O MP exige `payer.email` e o guest não tem. O client monta `pedido-{8 hex do pedido}@{MercadoPago:DominioEmailPagadorPix}`
(padrão `casadababa.com.br`) quando o comando vem sem e-mail. Não é um endereço real: nada é enviado para ele.

## Fallback do site

Em `409` ou `503` o site mostra o link de pagamento do Mercado Pago (`linkPagamento` da cobrança do pedido), que continua
válido e é estendido junto com o Pix. O QR e o copia-e-cola não vão para log.
