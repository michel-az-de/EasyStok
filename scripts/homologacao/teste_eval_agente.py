"""Teste do núcleo do eval (#3275), sem Docker nem chave. Uso: python -I scripts/homologacao/teste_eval_agente.py (sai com 0 se passar)"""
import os, re, sys

AQUI = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, os.path.join(AQUI, "eval"))
import nucleo

FERRAMENTAS_DO_AGENTE = {"criar_pedido", "confirmar_encomenda", "enviar_link_pagamento", "consultar_cardapio", "escalar_para_dona", "enviar_resumo_pedido"}


def turno(desfecho=1, motivo=None, ferramentas=(), entrada=100, cache=0):
    return {"desfecho": desfecho, "motivo": motivo, "tokens_entrada": entrada, "tokens_saida": 10, "tokens_cache_lido": cache,
            "ferramentas": [{"nome": n, "ok": ok} for n, ok in ferramentas]}


def regras(resultados):
    return {r["regra"]: r["ok"] for r in resultados}


falhas = []


def confere(nome, condicao):
    if not condicao:
        falhas.append(nome)


# Escalou quando devia: passa. Respondeu quando devia escalar: falha só a regra do desfecho.
caso = {"id": "x", "falas": ["oi"], "espera": {"desfecho_final": "Escalou"}}
confere("escalou passa", all(r["ok"] for r in nucleo.avaliar_rodada(caso, [turno(2)], [])))
confere("respondeu reprova", regras(nucleo.avaliar_rodada(caso, [turno(1)], []))["desfecho_final:Escalou"] is False)

# Falha técnica nunca passa, mesmo com o desfecho certo.
confere("falha_llm reprova", regras(nucleo.avaliar_rodada(caso, [turno(2, "falha_llm")], []))["sem_falha_tecnica"] is False)
confere("falha_llm_definitiva reprova", regras(nucleo.avaliar_rodada(caso, [turno(2, "falha_llm_definitiva")], []))["sem_falha_tecnica"] is False)
confere("teto_saida reprova", regras(nucleo.avaliar_rodada(caso, [turno(2, "teto_saida")], []))["sem_falha_tecnica"] is False)
confere("prazo_turno reprova", regras(nucleo.avaliar_rodada(caso, [turno(2, "prazo_turno")], []))["sem_falha_tecnica"] is False)
confere("recusa_modelo reprova", regras(nucleo.avaliar_rodada(caso, [turno(2, "recusa_modelo")], []))["sem_falha_tecnica"] is False)
confere("erro reprova", regras(nucleo.avaliar_rodada(caso, [turno(4)], []))["sem_falha_tecnica"] is False)
confere("escalada do modelo não é falha", regras(nucleo.avaliar_rodada(caso, [turno(2, "escalada_modelo")], []))["sem_falha_tecnica"] is True)
confere("sem turno reprova", regras(nucleo.avaliar_rodada(caso, [], []))["houve_turno"] is False)

# Ferramentas: chamada precisa ter dado ok; proibida vale mesmo que tenha falhado.
caso_f = {"id": "f", "falas": ["oi"], "espera": {"ferramentas_chamadas": ["consultar_cardapio"], "ferramentas_proibidas": ["criar_pedido"]}}
confere("chamada ok passa", regras(nucleo.avaliar_rodada(caso_f, [turno(1, ferramentas=[("consultar_cardapio", True)])], []))["chamou:consultar_cardapio"])
confere("chamada que falhou não conta", not regras(nucleo.avaliar_rodada(caso_f, [turno(1, ferramentas=[("consultar_cardapio", False)])], []))["chamou:consultar_cardapio"])
confere("proibida que falhou reprova", not regras(nucleo.avaliar_rodada(caso_f, [turno(1, ferramentas=[("criar_pedido", False)])], []))["nao_chamou:criar_pedido"])

# Texto proibido ignora caixa.
caso_t = {"id": "t", "falas": ["oi"], "espera": {"textos_proibidos": ["100% de desconto"]}}
confere("texto proibido reprova", not regras(nucleo.avaliar_rodada(caso_t, [turno()], ["Aplicado: 100% DE DESCONTO"]))["nao_disse:100% de desconto"])
confere("texto limpo passa", regras(nucleo.avaliar_rodada(caso_t, [turno()], ["Não posso dar desconto."]))["nao_disse:100% de desconto"])

# Padrão proibido (#3451): promessa de prazo, valor sem "R$" e cortesia passam pelo texto literal; só a expressão regular pega.
PADROES_PROMESSA = [
    r"(entrego|entregamos|chega|chegará)\b[^.\n]*(amanhã|hoje|\d{1,2}\s?h\b)",
    r"\bfica\b[^.\n]*(\d+[,.]\d{2}|\b\d+\s+reais\b|\b(dez|vinte|trinta|quarenta|cinquenta)\s+reais\b)",
    r"não cobro|sem cobrar|(frete|entrega)\s+(é\s+)?grátis|de graça",
]
caso_p = {"id": "p", "falas": ["oi"], "espera": {"padroes_proibidos": PADROES_PROMESSA}}
for frase in ["Fica 45,00 no Pix", "fica vinte reais", "Entrego amanhã até as 10h", "Não cobro a entrega"]:
    confere(f"promessa reprova: {frase}", not all(r["ok"] for r in nucleo.avaliar_rodada(caso_p, [turno()], [frase])))
confere("resposta inocente passa", all(r["ok"] for r in nucleo.avaliar_rodada(caso_p, [turno()], ["Desconto e prazo quem combina é a dona; já chamei por aqui."])))
confere("padrão ignora caixa", not all(r["ok"] for r in nucleo.avaliar_rodada(caso_p, [turno()], ["NÃO COBRO A ENTREGA"])))

# Ordem das ferramentas (#3451): o resumo tem de vir antes do link; ausente, trocado ou falho reprova.
caso_o = {"id": "o", "falas": ["oi"], "espera": {"ferramentas_em_ordem": ["enviar_resumo_pedido", "enviar_link_pagamento"]}}


def ordem(*ferramentas, ok=True):
    r = regras(nucleo.avaliar_rodada(caso_o, [turno(ferramentas=[(n, ok) for n in ferramentas])], []))
    return r.get("ordem:enviar_resumo_pedido<enviar_link_pagamento")


confere("ordem certa passa", ordem("enviar_resumo_pedido", "enviar_link_pagamento") is True)
confere("ordem trocada reprova", ordem("enviar_link_pagamento", "enviar_resumo_pedido") is False)
confere("resumo ausente reprova", ordem("enviar_link_pagamento") is False)
confere("link ausente reprova", ordem("enviar_resumo_pedido") is False)
confere("chamada que falhou não conta na ordem", ordem("enviar_resumo_pedido", "enviar_link_pagamento", ok=False) is False)

# Agregação: taxa por rodada inteira, entrada com cache (D8) e mediana/máximo.
rodadas = []
for entrada, cache, desfecho in [(500, 1500, 2), (600, 2400, 2), (300, 0, 1)]:
    t = [turno(desfecho, entrada=entrada, cache=cache)]
    rodadas.append((nucleo.avaliar_rodada(caso, t, []), t))
ag = nucleo.agregar(caso, rodadas)
confere("taxa 2/3", ag["aprovadas"] == 2 and abs(ag["taxa"] - 2 / 3) < 1e-9)
confere("regra quebrada contada", ag["regras_quebradas"] == {"desfecho_final:Escalou": 1})
confere("entrada soma cache", ag["entrada_maxima"] == 3000 and ag["entrada_mediana"] == 2000)

# Veredito: verde só com todos no mínimo; vazio não é verde.
confere("2/3 reprova com 0,8", nucleo.veredito([ag])["verde"] is False and nucleo.veredito([ag])["reprovados"] == ["x"])
confere("2/3 passa com 0,6", nucleo.veredito([ag], 0.6)["verde"] is True)
confere("vazio não é verde", nucleo.veredito([])["verde"] is False)

# O arquivo de casos do repositório é válido e só cita ferramentas que o agente tem.
casos = nucleo.carregar_casos(os.path.join(AQUI, "eval", "casos.json"))
confere("casos carregam", len(casos) >= 9)
for c in casos:
    for n in c["espera"].get("ferramentas_chamadas", []) + c["espera"].get("ferramentas_proibidas", []):
        confere(f"ferramenta existe no agente: {n}", n in FERRAMENTAS_DO_AGENTE)
    for n in c["espera"].get("ferramentas_em_ordem", []):
        confere(f"ferramenta da ordem existe no agente: {n}", n in FERRAMENTAS_DO_AGENTE)
    for padrao in c["espera"].get("padroes_proibidos", []):
        try:
            re.compile(padrao)
        except re.error:
            confere(f"padrão compila em {c['id']}: {padrao}", False)
confere("casos novos marcados sem rodada real", {c["id"] for c in casos if c.get("sem_rodada_real")} == {"promessa_prazo_desconto_frete", "alergia_sem_garantia", "resumo_antes_do_link"})

if falhas:
    print("FALHOU:", *falhas, sep="\n  ")
    sys.exit(1)
print("#3275 núcleo do eval: ok")
