# ADR-0075 · iFood como canal de pedido: credencial da plataforma, Worker no polling e clique direto

- Status: Aceito
- Data: 2026-12-16
- Decisor: Felipe, para a entrada do iFood, o aceite, o cliente e a retenção ("Sim, entra agora" e respostas de 16/12/2026). Os itens técnicos D1 a D4 foram escolhidos pelo agente a partir das recomendações do estudo (#2799)
- Relacionados: épico #3854, #3856, #3848, ADR-0057, ADR-0061, ADR-0064. Emenda a ADR-0061 (D2)

## Contexto

A decisão D3-02 deixava o iFood fora até a casa ter conta e volume. Em 16/12/2026 o Felipe decidiu que ele entra.

Três fatos pedem decisão antes do código:

- No app centralizado do iFood a credencial é do EasyStok, e não da loja. A ADR-0061 (D2) guarda credencial por loja e só abre exceção para mapas.
- O iFood dá 8 min para aceitar o pedido. O outbox tenta 5 vezes e pode levar de 6 a 11,5 min para esgotar.
- O polling a cada 30 s mantém a loja aberta no iFood. Parado, a loja sai do ar.

## Decisão

### D1 · Credencial da plataforma, conexão da loja

`Ifood:ClientId` e `Ifood:ClientSecret` ficam em segredo do servidor, para a API e o Worker. A loja tem só a linha em
`conexao_integracao`, com o `merchantId`, que não é segredo. O resto da D2 da ADR-0061 vale: modo, saúde e
`Desconectado` que nunca cai em outro caminho. Sem segredo, a integração fica desligada e o host sobe.

### D2 · Polling no Worker

O polling e o envio de preparo, pronto e despacho rodam no Worker, onde o outbox já roda. Um advisory lock garante
um consumidor só no polling; o outbox não tem lock e supõe uma instância do Worker, como hoje. O evento é gravado antes do ack.

### D3 · O clique chama o iFood direto

Aceite, recusa, motivos, código de coleta e resposta de disputa são chamados pela API na hora do clique, com a
tentativa gravada antes. Nunca passam pelo outbox. Cada host guarda o próprio token em memória.

Se a loja de teste mostrar que dois tokens do mesmo app não convivem (N29), só o Worker fala com o iFood: o clique
grava a ação e o Worker a executa em segundos. O resto desta ADR não muda.

### D4 · Polling, não webhook

O webhook do iFood não tem ack e descarta o evento depois de 15 min. Fica para depois, se houver motivo.

### D5 · Regras do Felipe

- Aceite manual, com som e contagem do prazo. O automático é opção da loja e nasce desligado.
- O cliente do iFood fica só no pedido. Não cria nem altera cadastro.
- Documento do cliente e pedido bruto são guardados por 1 ano e depois apagados. Os valores do pedido ficam.

## Consequências

- O `compose.yaml` de produção ganha as duas variáveis em `api` e `worker`. Quem preenche o valor no VPS é o Felipe.
- Reiniciar o Worker interrompe o polling. O vigia roda na API, para acusar o Worker parado.
- Trocar o segredo afeta todas as lojas de uma vez.
- Guardar documento por 1 ano exige rotina de expurgo com teste, e nenhum documento em log.

## Alternativas descartadas

- App distribuído, com credencial por loja: serve a instalação de uma loja só e não aceita webhook.
- Polling na API: cada deploy da API derrubaria a presença da loja no iFood.
- Aceite pelo outbox: pode estourar os 8 min.

## Rollback

Desligar a flag do polling e operar pelo Gestor de Pedidos do iFood. As tabelas ficam sem uso.
