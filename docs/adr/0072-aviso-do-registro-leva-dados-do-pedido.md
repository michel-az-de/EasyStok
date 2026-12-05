# ADR-0072 · Aviso do registro leva cliente, telefone e endereço

- Status: Aceito
- Data: 2026-11-30
- Decisor: Felipe (pedido da dona da loja, registrado na issue #3539)
- Revê: regra do #2211 ("só o primeiro nome do cliente; nada de telefone ou endereço") no aviso do registro
- Relacionados: issue #3539; PR #3541; `EasyStock.Application/Services/Notifications/AvisosDaEquipe.cs`;
  `EasyStock.Application/UseCases/Atendimento/Comanda/GerarPedidoConversaUseCase.cs`

## Contexto

O #2211 manda à equipe, pelo WhatsApp da loja, só o primeiro nome do cliente, sem telefone nem endereço. Para o
pedido registrado pela equipe (#3539), a dona pediu o pedido completo: cliente, telefone, endereço, itens, entrega
e o link para abrir na cozinha. Sem isso a equipe precisa abrir o sistema para agir.

O aviso do registro usa a rotina e o modelo "Pedido com o canhoto" já inscritos pelas lojas. Os modelos ficam no
banco: o seed só republica quando a versão sobe e não sobrescreve um modelo editado por pessoa, e a cópia por
empresa tem prioridade. Por isso o código não pode supor a versão 3 do corpo.

## Decisão

1. **O aviso do registro leva cliente, telefone e endereço**, além do pedido e do link. Campo sem valor não vai no
   payload. Esta decisão revê a regra do #2211 só para este aviso; os demais avisos da equipe seguem sem telefone
   nem endereço.
2. **Pedido sem pagamento leva o total como a receber.** O payload manda `aguardando` e `aReceber` com o total. Um modelo
   antigo ou editado, que só conhece a receber, diz "na fila, a receber R$ X", nunca "pago". Teste:
   `ModeloV2AntigoNaoDizPagoParaPedidoAguardandoPagamento`.
3. **Reserva do canhoto antigo.** Na entrega o aviso antigo do canhoto é suprimido, porque o do registro o substitui.
   Se o do registro não grava, o antigo sai com a mesma chave `aviso-equipe-canhoto:<pedido>`. Se o do registro grava,
   o antigo nunca sai. A chave impede duplicata.
4. **Log sem dado pessoal.** A falha guarda o tipo da exceção e a pilha (`StackTrace`), nunca a mensagem, que pode
   trazer valores do pedido.

## Limitação conhecida

Um modelo editado à mão que ignore `aReceber` e escreva "pago" fixo não é coberto pelo código. Nenhum código de
produção o corrige sozinho; a correção é a edição do modelo pela dona ou por quem a atende.

## Consequências

- Equipe inscrita recebe o aviso do registro sem nova inscrição e sem mudança de dados em produção.
- Aviso do registro e canhoto antigo nunca saem juntos para o mesmo pedido.
