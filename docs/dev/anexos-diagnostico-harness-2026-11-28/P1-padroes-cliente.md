# P1 · Estado dos padrões pedidos pela cliente (28/11/2026)

Base: `master` `b4b86786f`, só leitura. A frente bateu o teto de chamadas antes de gravar; este arquivo foi escrito pela sessão coordenadora a partir do retorno dela.

| Padrão | Estado | Quem escreve | Evidência | Por que não chega ou não parece profissional |
|---|---|---|---|---|
| A(i) Comanda de cozinha em etiqueta ou cupom | Entregue (S52) | Código (modelo Scriban) | `MontarComandaUseCase`; `DocumentosImpressosController.cs:106` | #1632 (bilhete da casa no papel) aberta |
| A(ii) Resumo do pedido na conversa | Entregue | Código (imagem e legenda com campos, `ResumoPedidoAtendimento.cs:34`) | `EnviarResumoPedidoFerramenta.cs:20` | Só sai se o LLM chamar a ferramenta |
| A(iii) Comanda como link | Entregue, opcional | Código (texto fixo com link) | `EnviarCardapioImagemFerramenta.cs:72` | Rebaixada no plano 20 depois de 3 links em 5 minutos (#2516) |
| B Foto de produto e cardápio | Parcial | Código (legenda "nome, preço") | `EnviarFotoProdutoFerramenta.cs:55` | Só sai se o LLM oferecer e o cliente aceitar; até 3 por turno; recusa item sem foto; cardápio some se `CardapioImagemUrl` estiver vazio |
| C Recibo | Falta para a cliente | Código | plano 22; #2937; #3190 | Plano 22 mediu em 22/11 que nenhum canhoto chegou a cliente real; pós-merge da #3190 pendente. Existe o aviso "Pagamento confirmado" (`RegraAutomatica.cs:55`) |
| D Avisos | Parcial | Código, por evento | `NotificarClienteStatusPedidoHandler.cs:54` | Cobre pago, em preparo, saiu, entregue, pronto e cancelado. Falta "pronto para retirada" próprio e atraso para a cliente (#2217 aberta) |
| E Mensagens cordiais | Parcial | Código | `DispararAutomacaoUseCase.cs:115`; `RespostaSemIa.cs:16`; `RegraAutomatica.cs:71` | Saudação e fora de horário existem. S75 nasce desligada. S76 (agradecimento) e S77 (cardápio por palavra) faltam. Modelos locais (S79 a S86) existem, com "0 modelos enviados" até 22/11 segundo o plano 23 |

## Mapa de quem escreve (parcial, 11 tipos)

- Texto fixo do código: 3 (saudação, fora de horário, link de pagamento).
- Texto fixo com campos: 5 (resumo, aviso de preparo ou entrega, pago, recibo, pronto).
- Texto livre do LLM: 3 (cardápio falado, pergunta de endereço, retomada).
- Em 3 dos tipos de código, a mensagem só sai se o LLM decidir chamar a ferramenta.
- Despedida e encaminhamento para a equipe: não conferidos.

## As 23 ferramentas

- Ler (6): `consultar_cardapio`, `consultar_pedido`, `consultar_entrega`, `consultar_caderno`, `listar_janelas`, `listar_endereco_salvo`.
- Gravar pedido (4): `criar_pedido`, `confirmar_encomenda`, `validar_endereco`, `confirmar_endereco`.
- Pagar (1): `enviar_link_pagamento`.
- Cadastro (5): `cadastrar_cliente`, `registrar_interesse`, `registrar_nota`, `registrar_restricao`, `registrar_avaliacao`.
- Enviar mídia (3): `enviar_foto_produto`, `enviar_cardapio_imagem`, `enviar_resumo_pedido`.
- Escalar e encerrar (4): `escalar_para_dona`, `encaminhar_para_responsavel`, `avisar_gestao`, `encerrar_conversa`.

## Sem medir

Texto dos modelos S13 no banco; a mensagem de espera da escalada; a S78; o uso real de cada peça em produção.
