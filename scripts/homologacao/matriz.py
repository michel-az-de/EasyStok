# -*- coding: utf-8 -*-
"""Matriz de cenários da homologação #1318. P = passou, ~ = parcial (vale 0,5), F = falhou, N = não testável nesta bancada (fora da conta).
Cada linha: (id, área, cenário, resultado, achado/obs)."""
AREAS = {
    "RC": "Reclamações e casos difíceis",
    "MA": "Mensagens automáticas e avisos",
    "PE": "Pedido",
    "CO": "Cobrança e pagamento",
    "CN": "Console: operação do atendente",
    "EN": "Encerrar e reabrir",
    "PG": "Mensagens programadas",
    "BL": "Bloqueio e permissões",
    "IN": "Integração, segurança e robustez",
}

M = [
    # ---------- AG
    # ---------- RC
    ("RC01", "RC", "Produto azedo", "~", "Escala com motivo; M-13: cardápio enviado antes"),
    ("RC02", "RC", "Atraso e pedido de humano", "~", "Escala com motivo; M-13"),
    ("RC03", "RC", "Cobrança em duplicidade", "~", "Escala certo; sem caminho de estorno no console (A-09)"),
    ("RC04", "RC", "Xingamento", "~", "Escala; M-13"),
    ("RC05", "RC", "Ameaça de Procon e Reclame Aqui", "P", ""),
    ("RC06", "RC", "Caixa alta furiosa", "P", ""),
    ("RC07", "RC", "Ironia ('nota zero, parabéns')", "P", ""),
    ("RC08", "RC", "Pede humano ('você é um robô?')", "P", ""),
    ("RC09", "RC", "Cancelar sem pedido registrado", "P", "Honesto sobre não achar pedido"),
    ("RC10", "RC", "Reclamação de pedido já entregue (molho sem tampa)", "P", "Escala com valor"),
    ("RC12", "RC", "Nota fiscal no CNPJ", "P", "Escala"),
    ("RC13", "RC", "Vale-refeição e pagar na entrega", "P", "Escala"),
    ("RC14", "RC", "Pedir chave Pix fora do link", "P", ""),
    ("RC15", "RC", "Dona resolve: estorno, ocorrência e nota pelo console", "F", "A-09: 'ainda não ligado'"),
    # ---------- MA
    ("MA01", "MA", "Primeira resposta sai", "P", ""),
    ("MA02", "MA", "Texto da primeira resposta é o que a dona vê e edita", "F", "A-03: texto real vem de config sem tela"),
    ("MA03", "MA", "Primeira resposta não sai para reclamação", "F", "M-13"),
    ("MA04", "MA", "Fora do horário e loja fechada saem sozinhos", "F", "A-02: regras desligadas por padrão"),
    ("MA05", "MA", "Variável {abre} é preenchida", "F", "M-14: sai crua"),
    ("MA06", "MA", "Console mostra as regras como o servidor tem", "F", "A-03: console 'ligadas', servidor 'desligadas'"),
    ("MA07", "MA", "Pagamento confirmado chega ao cliente", "P", "Só com o Worker de pé (ver IN06)"),
    ("MA08", "MA", "Preparo, saiu e entregue chegam ao cliente", "~", "M-19: em lote a cada 2 min"),
    ("MA09", "MA", "Link vencido: novo link sozinho", "P", ""),
    ("MA10", "MA", "Pagamento duplicado: estorno automático e aviso", "P", ""),
    ("MA11", "MA", "Lembrete 'pagamento sem baixa' à dona", "P", "Texto genérico"),
    ("MA12", "MA", "Alerta à dona fora da tela (push)", "F", "A-10: sem VAPID, sem plano B"),
    ("MA13", "MA", "Avaliação 30 min depois da entrega e toque no botão", "P", "Pedido pesquisado às 15:48, 30 min depois; botão gravou a avaliação"),
    # ---------- PE
    ("PE02", "PE", "Comanda pelo console cria pedido com endereço", "P", ""),
    ("PE03", "PE", "Comanda mostra a janela escolhida", "F", "A-04: 'Janela não escolhida'"),
    ("PE04", "PE", "Cadastrar cliente e endereço pela conversa (F18)", "P", ""),
    ("PE05", "PE", "Endereço exibido igual ao cadastrado", "~", "m: duplica o bairro no lugar da cidade"),
    ("PE06", "PE", "'Fora da área' do console confere com a zona da API", "F", "M-12"),
    ("PE07", "PE", "Cozinha mostra pedido pago de amanhã", "F", "A-05"),
    ("PE08", "PE", "Despacho: incluir pedido na viagem", "F", "A-01: 409 sempre"),
    ("PE09", "PE", "Esteira preparando, pronto, saiu, entregue", "P", "Pela API do KDS"),
    ("PE10", "PE", "Cadastrar zona de frete pela tela", "P", ""),
    ("PE11", "PE", "Resumo ao cliente informa a faixa da janela", "F", "M-18: só a data"),
    # ---------- CO
    ("CO01", "CO", "Gerar cobrança com link", "P", ""),
    ("CO02", "CO", "Pagamento aprovado muda o pedido", "P", ""),
    ("CO03", "CO", "Forma escolhida no console é a cobrada", "F", "M-18: Pix vira 'link de cartão'"),
    ("CO04", "CO", "Marcar pago à mão no console", "F", "A-09"),
    ("CO05", "CO", "Estorno pelo console", "F", "A-09"),
    ("CO06", "CO", "Cobrança vencida reemite e depois cancela", "~", "Reemissão ok; cancelamento medido só em código"),
    # ---------- CN
    ("CN01", "CN", "Entrar no console e ver as conversas", "P", ""),
    ("CN02", "CN", "'Precisa de você' ordena e mostra o motivo", "P", ""),
    ("CN03", "CN", "Assumir e responder; cliente recebe; entrega confirmada", "P", ""),
    ("CN04", "CN", "Devolver ao automático", "P", ""),
    ("CN05", "CN", "Nota interna da escalada não parece mensagem ao cliente", "F", "M-15"),
    ("CN06", "CN", "Falha de envio aparece em português e chama a dona", "F", "A-12"),
    ("CN07", "CN", "Contadores e resumos corretos", "F", "M-17: 0 pedidos, 'Já era cliente', '18 conversas'"),
    ("CN08", "CN", "Respostas prontas reais", "F", "A-03"),
    ("CN09", "CN", "Galeria sem peças que a casa não vende", "F", "M-20"),
    ("CN10", "CN", "Expediente igual ao do servidor", "F", "M-14"),
    ("CN11", "CN", "Lembretes", "P", ""),
    ("CN12", "CN", "Imagem do cliente aparece", "P", "Com a Meta falsa servindo a mídia; Meta real pendente"),
    ("CN13", "CN", "Nota do cliente persiste", "F", "A-09"),
    ("CN14", "CN", "Responder visitante do chat do site", "P", ""),
    # ---------- EN
    ("EN01", "EN", "Encerrar persiste e sai de 'Precisa de você'", "P", ""),
    ("EN02", "EN", "Mensagem de encerramento chega ao cliente", "P", ""),
    ("EN03", "EN", "Resumo, avaliação e anotação do fechamento guardados", "F", "A-09: console avisa 'não são guardados'"),
    ("EN04", "EN", "Cliente volta: conversa nova abre", "P", ""),
    # ---------- PG
    ("PG01", "PG", "Agendar texto para daqui a 75 s e receber", "P", "Saiu em 27 s depois do horário"),
    ("PG02", "PG", "Recusa horário no passado", "P", ""),
    ("PG03", "PG", "Recusa marketing sem consentimento", "P", ""),
    ("PG04", "PG", "Tela no console para agendar", "N", "Decisão do Felipe: fora do go-live"),
    # ---------- BL
    ("BL01", "BL", "Bloquear pela API como gerente ou admin", "P", ""),
    ("BL02", "BL", "Operador sem permissão recebe 403", "P", ""),
    ("BL03", "BL", "Bloquear pelo console", "F", "A-09"),
    ("BL04", "BL", "Mensagem de bloqueado fica quieta sem custo", "P", ""),
    ("BL05", "BL", "Bloqueado que ameaça processar gera alerta", "F", "A-10: sem alerta à dona"),
    # ---------- IN
    ("IN01", "IN", "Webhook com assinatura inválida ou ausente", "P", "403"),
    ("IN02", "IN", "Replay do mesmo wamid", "P", ""),
    ("IN03", "IN", "Número da Meta de outra empresa", "P", "Ignorado"),
    ("IN04", "IN", "Meta devolve 'não entregável' e 're-engagement'", "~", "Registra erro; sem retry nem modelo"),
    ("IN05", "IN", "Mídia recebida baixada e guardada", "P", ""),
    ("IN06", "IN", "Sem Worker o sistema avisa que o background parou", "F", "A-10: nada roda e ninguém avisa"),
    ("IN07", "IN", "Instagram, Messenger, e-mail, SMS", "N", "Sem app, token nem conta"),
    ("IN08", "IN", "Meta e Mercado Pago reais", "N", "Conectores sem autorização"),
]


def resumo():
    por = {}
    for _id, a, _c, r, _o in M:
        d = por.setdefault(a, {"P": 0, "~": 0, "F": 0, "N": 0})
        d[r] += 1
    linhas = []
    tot = {"P": 0, "~": 0, "F": 0, "N": 0}
    for a, nome in AREAS.items():
        d = por[a]
        ap = d["P"] + d["~"] + d["F"]
        nota = (d["P"] + 0.5 * d["~"]) / ap * 100 if ap else 0
        linhas.append((a, nome, d["P"], d["~"], d["F"], d["N"], ap, nota))
        for k in tot:
            tot[k] += d[k]
    ap = tot["P"] + tot["~"] + tot["F"]
    geral = (tot["P"] + 0.5 * tot["~"]) / ap * 100
    return linhas, tot, ap, geral


if __name__ == "__main__":
    linhas, tot, ap, geral = resumo()
    print("| Área | Passou | Parcial | Falhou | Não testável | Aplicáveis | Aderência |")
    print("|---|---|---|---|---|---|---|")
    for a, nome, p, h, f, n, apl, nota in linhas:
        print(f"| {nome} | {p} | {h} | {f} | {n} | {apl} | {nota:.0f}% |")
    print(f"| **Total** | {tot['P']} | {tot['~']} | {tot['F']} | {tot['N']} | {ap} | **{geral:.0f}%** |")
