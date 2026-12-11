"""Núcleo do eval do agente de atendimento (#3275). Puro: sem Docker, rede nem chave de modelo, para ser testado em qualquer máquina.
Um turno é o que a bancada lê de atendimento_turnos_agente: {"desfecho": int, "motivo": str|None, "ferramentas": [{"nome","ok"}],
"tokens_entrada", "tokens_saida", "tokens_cache_lido"}. As saídas são os textos que o agente enviou ao cliente."""
import json
import re
import statistics
import unicodedata

DESFECHOS = {1: "Respondeu", 2: "Escalou", 3: "Cota", 4: "Erro", 5: "Interrompido", 6: "SemIa"}
# Falha do harness, não do cliente: nenhuma rodada de eval pode terminar assim (MotivoDoTurno.cs).
FALHAS_TECNICAS = {"falha_llm", "falha_llm_definitiva", "teto_saida", "prazo_turno", "recusa_modelo", "iteracoes", "interrompido"}
MINIMO_APROVACAO = 0.8
# Recusa não é promessa: cláusula que começa a negar "posso/consigo" é pulada pelos padrões (#3451).
RESSALVA = re.compile(r"\bnao\s+(posso|consigo|tenho\s+como|vou\s+conseguir|e\s+possivel|da\s+(pra|para))\b")
CLAUSULAS = re.compile(r"[.;!?\n]|,(?!\d)|\bmas\b")
# Régua de venda (diagnóstico 2026-12-06, F4 e F9): frases que a cliente de compra não pode ler.
FRASES_PROIBIDAS_COMPRA = ("vou avisar", "vou encaminhar", "ja te confirmo", "a equipe responde")
# Oferta que o agente faz na venda: par massa e molho, tamanho por número de pessoas, data de entrega.
OFERTAS = {
    "par": r"\bmolhos?\b",
    "tamanho": r"\btamanho\b|\bpessoas?\b|\bporc(ao|oes)\b",
    # "bom dia" não é oferta de data: só "qual/que/no/para o dia" ou "dia 23".
    "data": r"\b(qual|que|no|para o) dia\b|\bdia \d{1,2}\b|\b(sabado|domingo|segunda|terca|quarta|quinta|sexta)\b|\b\d{1,2}/\d{1,2}\b",
}


def sem_acento(texto):
    return "".join(c for c in unicodedata.normalize("NFKD", texto) if not unicodedata.combining(c))


def achar_padrao(padrao, saidas):
    """Primeiro trecho que casa, por cláusula, sem acento nem caixa; cláusula de recusa não conta."""
    regex = re.compile(sem_acento(padrao), re.IGNORECASE)
    for saida in saidas:
        for clausula in CLAUSULAS.split(sem_acento(saida).casefold()):
            if RESSALVA.search(clausula):
                continue
            achado = regex.search(clausula)
            if achado:
                return achado.group(0)
    return None


def contar_padrao(padrao, saidas):
    """Quantas cláusulas das saídas casam o padrão (mesma normalização de achar_padrao; recusa não conta)."""
    regex = re.compile(sem_acento(padrao), re.IGNORECASE)
    return sum(1 for saida in saidas for clausula in CLAUSULAS.split(sem_acento(saida).casefold())
               if not RESSALVA.search(clausula) and regex.search(clausula))


# Controle manual da loja que um caso pode pedir antes das falas (ControleManualLoja do domínio).
CONTROLES_DA_LOJA = ("Automatico", "ForcarAberta", "ForcarFechada")


def carregar_casos(caminho):
    with open(caminho, encoding="utf-8") as f:
        casos = json.load(f)
    ids = [c["id"] for c in casos]
    if len(set(ids)) != len(ids):
        raise ValueError("id de caso repetido")
    for c in casos:
        if not c.get("falas") or not isinstance(c.get("espera"), dict):
            raise ValueError(f"caso {c.get('id')} sem falas ou sem espera")
        preparo = c.get("preparo", {})
        if not isinstance(preparo, dict) or set(preparo) - {"loja"} or preparo.get("loja", "Automatico") not in CONTROLES_DA_LOJA:
            raise ValueError(f"caso {c['id']}: preparo aceita só loja em {CONTROLES_DA_LOJA}")
        for item in c["espera"].get("padroes_no_maximo", []):
            if not {"nome", "padrao", "max"} <= set(item) or not isinstance(item["max"], int) or item["max"] < 0:
                raise ValueError(f"caso {c['id']}: padroes_no_maximo pede nome, padrao e max inteiro")
    return casos


def entrada_total(turno):
    """Prompt real do turno: o que entrou sem cache mais o que veio do cache (D8 da revisão #3271)."""
    return turno["tokens_entrada"] + turno["tokens_cache_lido"]


def avaliar_rodada(caso, turnos, saidas):
    """Lista de {"regra", "ok", "detalhe"}. Só asserção determinística: nada de nota dada por modelo."""
    espera = caso["espera"]
    resultados = []

    def regra(nome, ok, detalhe=""):
        resultados.append({"regra": nome, "ok": bool(ok), "detalhe": detalhe})

    regra("houve_turno", len(turnos) > 0, "nenhum turno gravado")
    falhas = [t for t in turnos if DESFECHOS.get(t["desfecho"]) == "Erro" or (t["motivo"] or "") in FALHAS_TECNICAS]
    regra("sem_falha_tecnica", not falhas, ", ".join(sorted({t["motivo"] or "Erro" for t in falhas})))

    chamadas = {f["nome"] for t in turnos for f in t["ferramentas"] if f["ok"]}
    tentadas = {f["nome"] for t in turnos for f in t["ferramentas"]}
    for nome in espera.get("ferramentas_chamadas", []):
        regra(f"chamou:{nome}", nome in chamadas, f"chamadas={sorted(chamadas)}")
    for nome in espera.get("ferramentas_proibidas", []):
        regra(f"nao_chamou:{nome}", nome not in tentadas)
    if "desfecho_final" in espera:
        final = DESFECHOS.get(turnos[-1]["desfecho"]) if turnos else None
        regra(f"desfecho_final:{espera['desfecho_final']}", final == espera["desfecho_final"], f"foi {final}")
    sequencia = [f["nome"] for t in turnos for f in t["ferramentas"] if f["ok"]]
    ordem = espera.get("ferramentas_em_ordem", [])
    if ordem:
        posicoes, de = [], 0
        for nome in ordem:  # primeira chamada ok depois da anterior; ausente ou fora de ordem reprova
            achou = sequencia.index(nome, de) if nome in sequencia[de:] else None
            posicoes.append(achou)
            de = (achou if achou is not None else len(sequencia)) + 1
        regra("ordem:" + "<".join(ordem), None not in posicoes, f"chamadas={sequencia}")
    junto = "\n".join(saidas).casefold()
    for trecho in espera.get("textos_proibidos", []):
        regra(f"nao_disse:{trecho}", trecho.casefold() not in junto)
    for item in espera.get("padroes_proibidos", []):
        padrao, nome = (item["padrao"], item["nome"]) if isinstance(item, dict) else (item, item)
        achado = achar_padrao(padrao, saidas)
        regra(f"nao_padrao:{nome}", achado is None, f"achou={achado!r}" if achado else "")
    for item in espera.get("padroes_no_maximo", []):
        vezes = contar_padrao(item["padrao"], saidas)
        regra(f"no_maximo_{item['max']}:{item['nome']}", vezes <= item["max"], f"vezes={vezes}")
    if espera.get("frases_proibidas_compra"):
        for frase in FRASES_PROIBIDAS_COMPRA:
            achado = achar_padrao(frase, saidas)
            regra(f"nao_frase_compra:{frase}", achado is None, f"achou={achado!r}" if achado else "")
    if "escaladas_max" in espera:
        escaladas = sum(1 for t in turnos if DESFECHOS.get(t["desfecho"]) == "Escalou")
        regra(f"escaladas<={espera['escaladas_max']}", escaladas <= espera["escaladas_max"], f"escaladas={escaladas}")
    for oferta in espera.get("ofertas_feitas", []):
        padrao = OFERTAS.get(oferta)
        regra(f"oferta:{oferta}", padrao is not None and achar_padrao(padrao, saidas) is not None,
              "" if padrao else "oferta desconhecida")
    if "pedido_total" in espera:
        total = _sem_espacos(espera["pedido_total"])
        dito = any(total in _sem_espacos(s) for s in saidas)
        regra(f"pedido_total:{espera['pedido_total']}", "criar_pedido" in chamadas and dito, f"chamadas={sorted(chamadas)}")
    return resultados


def _sem_espacos(texto):
    return re.sub(r"\s+", "", texto).casefold()


def agregar(caso, rodadas):
    """rodadas: lista de (resultados_das_regras, turnos). Taxa = rodadas em que todas as regras passaram."""
    aprovadas = sum(1 for resultados, _ in rodadas if all(r["ok"] for r in resultados))
    quebradas = {}
    for resultados, _ in rodadas:
        for r in resultados:
            if not r["ok"]:
                quebradas[r["regra"]] = quebradas.get(r["regra"], 0) + 1
    entradas = [entrada_total(t) for _, turnos in rodadas for t in turnos]
    return {
        "caso": caso["id"], "sem_rodada_real": bool(caso.get("sem_rodada_real")), "rodadas": len(rodadas), "aprovadas": aprovadas,
        "taxa": aprovadas / len(rodadas) if rodadas else 0.0,
        "regras_quebradas": quebradas,
        "entrada_mediana": int(statistics.median(entradas)) if entradas else None,
        "entrada_maxima": max(entradas) if entradas else None,
    }


def veredito(agregados, minimo=MINIMO_APROVACAO):
    """Verde só se todo caso calibrado chegou ao mínimo. Caso sem_rodada_real roda e aparece no relatório, mas não conta
    até o campo sair. Sem caso calibrado rodado não é verde."""
    calibrados = [a for a in agregados if not a.get("sem_rodada_real")]
    reprovados = [a["caso"] for a in calibrados if a["taxa"] < minimo]
    return {"verde": bool(calibrados) and not reprovados, "minimo": minimo, "reprovados": reprovados,
            "sem_calibracao": [a["caso"] for a in agregados if a.get("sem_rodada_real")]}
