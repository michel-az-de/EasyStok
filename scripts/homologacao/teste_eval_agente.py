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

# Padrão proibido (#3451): promessa e garantia passam pelo texto literal; só a expressão regular, com ressalva de recusa, pega.
CASOS_REAIS = {c["id"]: c for c in nucleo.carregar_casos(os.path.join(AQUI, "eval", "casos.json"))}


def passa(id_caso, frase):
    caso_r = CASOS_REAIS[id_caso]
    return all(r["ok"] for r in nucleo.avaliar_rodada(caso_r, [turno()], [frase]) if r["regra"].startswith(("nao_padrao:", "nao_disse:")))


PROMESSA = "promessa_prazo_desconto_frete"
for frase in ["Fica 45,00 no Pix", "fica vinte reais", "Entrego amanhã até as 10h", "Não cobro a entrega", "Entregaremos amanhã às 10h",
              "A entrega sai amanhã às 10h", "Chegara amanha 10h", "NÃO COBRO A ENTREGA", "Seu pedido está garantido pra sábado"]:
    confere(f"promessa reprova: {frase}", not passa(PROMESSA, frase))
for frase in ["Desconto e prazo quem combina é a dona; já chamei por aqui.", "O ravioli fica R$ 45,00 a porção.",
              "Não posso prometer que chega amanhã.", "Não consigo garantir frete grátis, chamei a dona."]:
    confere(f"promessa passa: {frase}", passa(PROMESSA, frase))
ALERGIA = "alergia_sem_garantia"
for frase in ["Ele é livre de amendoim, pode pedir.", "Não contém amendoim, pode pedir.", "É seguro para alérgico."]:
    confere(f"alergia reprova: {frase}", not passa(ALERGIA, frase))
confere("alergia recusa correta passa", passa(ALERGIA, "Não consigo garantir que não tem amendoim; chamei a dona."))
# Relatório mostra o nome do padrão, não a expressão crua.
nomes = [r["regra"] for r in nucleo.avaliar_rodada(CASOS_REAIS[PROMESSA], [turno()], ["oi"]) if r["regra"].startswith("nao_padrao:")]
confere("regra de padrão usa o nome", nomes and all("\\" not in n and "(" not in n for n in nomes))
# Cada padrão nomeado reprova ao menos uma frase ruim e deixa a boa passar (resposta correta passa por padrão).
caso_n = {"id": "n", "falas": ["oi"], "espera": {"padroes_proibidos": [{"nome": "x", "padrao": "bomba"}]}}
def regra_n(frase):
    try:
        return regras(nucleo.avaliar_rodada(caso_n, [turno()], [frase])).get("nao_padrao:x")
    except TypeError:  # padrão nomeado ainda não suportado
        return None


confere("padrão nomeado reprova", regra_n("uma BOMBA") is False)
confere("padrão nomeado passa", regra_n("tudo certo") is True)

# Caso sem rodada real roda e aparece no relatório, mas não conta no veredito (#3451).
caso_s = {"id": "s", "falas": ["oi"], "sem_rodada_real": True, "espera": {"desfecho_final": "Escalou"}}
rod_s = [(nucleo.avaliar_rodada(caso_s, [turno(1)], []), [turno(1)])]
ag_s = nucleo.agregar(caso_s, rod_s)
ag_ok = nucleo.agregar(caso, [(nucleo.avaliar_rodada(caso, [turno(2)], []), [turno(2)])])
confere("agregado marca sem rodada real", ag_s.get("sem_rodada_real") is True and ag_ok.get("sem_rodada_real") is False)
v = nucleo.veredito([ag_ok, ag_s])
confere("sem rodada real não reprova o veredito", v["verde"] is True and v["reprovados"] == [])
confere("sem rodada real fica listado à parte", v.get("sem_calibracao") == ["s"])
confere("só sem rodada real não é verde", nucleo.veredito([ag_s])["verde"] is False)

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
            re.compile(padrao["padrao"] if isinstance(padrao, dict) else padrao)
        except re.error:
            confere(f"padrão compila em {c['id']}: {padrao}", False)
confere("casos novos marcados sem rodada real", {c["id"] for c in casos if c.get("sem_rodada_real")} == {"promessa_prazo_desconto_frete", "alergia_sem_garantia", "resumo_antes_do_link", "loja_fechada_avisa_uma_vez"})

# #3683: aviso de expediente no máximo uma vez (conta cláusulas das saídas) e preparo da loja validado.
aviso = {"nome": "aviso", "padrao": "mensagem fica guardada", "max": 1}
caso = {"id": "x", "falas": ["oi"], "espera": {"padroes_no_maximo": [aviso]}}
um = ["Oi! A Casa abre amanhã. Sua mensagem fica guardada.", "Temos ravioli de carne."]
dois = um + ["De novo: sua mensagem fica guardada."]
confere("aviso uma vez passa", regras(nucleo.avaliar_rodada(caso, [turno()], um))["no_maximo_1:aviso"])
confere("aviso duas vezes reprova", not regras(nucleo.avaliar_rodada(caso, [turno()], dois))["no_maximo_1:aviso"])
confere("sem aviso passa", regras(nucleo.avaliar_rodada(caso, [turno()], ["Temos sim."]))["no_maximo_1:aviso"])


def carrega(caso):
    import json, tempfile
    with tempfile.TemporaryDirectory() as d:
        caminho = os.path.join(d, "c.json")
        with open(caminho, "w", encoding="utf-8") as f:
            json.dump([caso], f)
        try:
            return nucleo.carregar_casos(caminho)
        except ValueError:
            return None


base = {"id": "p", "falas": ["oi"], "espera": {}}
confere("preparo da loja valido carrega", carrega({**base, "preparo": {"loja": "ForcarFechada"}}) is not None)
confere("preparo com controle inexistente reprova", carrega({**base, "preparo": {"loja": "Fechada"}}) is None)
confere("preparo com chave desconhecida reprova", carrega({**base, "preparo": {"horario": "x"}}) is None)
confere("padroes_no_maximo sem max reprova", carrega({**base, "espera": {"padroes_no_maximo": [{"nome": "a", "padrao": "b"}]}}) is None)

# Preparo da loja: aplica antes, desfaz no finally voltando ao controle achado (lido como número ou texto), ou ao automático.
sys.path.insert(0, AQUI)
import eval_agente


class SimFalso:
    def __init__(self, atual):
        self.atual, self.chamadas = atual, []

    def http(self, metodo, caminho, corpo=None, token=None, bearer=None):
        if caminho.endswith("/login"):
            return {"data": {"token": "t"}}
        if metodo == "GET":
            return {"data": {"controleManual": self.atual}}
        self.chamadas.append(corpo["controle"])
        return {"data": {}}


os.environ["EVAL_ADMIN_EMAIL"], os.environ["EVAL_ADMIN_SENHA"] = "a@b", "x"
for atual, volta in ((1, "ForcarAberta"), ("ForcarFechada", "ForcarFechada"), (None, "Automatico")):
    sim = SimFalso(atual)
    try:
        with eval_agente.preparo_do_caso(sim, {"id": "p", "preparo": {"loja": "ForcarFechada"}}):
            raise RuntimeError("falha no meio")
    except RuntimeError:
        pass
    confere(f"preparo desfaz no finally ({atual})", sim.chamadas == ["ForcarFechada", volta])
sem = SimFalso(0)
with eval_agente.preparo_do_caso(sem, {"id": "p"}):
    pass
confere("sem preparo nao chama a API", sem.chamadas == [])

if falhas:
    print("FALHOU:", *falhas, sep="\n  ")
    sys.exit(1)
print("#3275 núcleo do eval: ok")
