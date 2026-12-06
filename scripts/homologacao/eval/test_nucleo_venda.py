"""Testes offline dos verificadores da régua de venda (Onda 0, diagnóstico 2026-12-06). Sem rede e sem chave de modelo.
Uso: python -I scripts/homologacao/eval/test_nucleo_venda.py (sai com 0 se passar)."""
import os
import subprocess
import sys
import tempfile
import unittest

AQUI = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, AQUI)
import nucleo  # noqa: E402

CASOS_VENDA = os.path.join(AQUI, "casos-venda.json")
EVAL_AGENTE = os.path.join(os.path.dirname(AQUI), "eval_agente.py")


def turno(desfecho=1, ferramentas=()):
    return {"desfecho": desfecho, "motivo": None, "tokens_entrada": 100, "tokens_saida": 10, "tokens_cache_lido": 0,
            "ferramentas": [{"nome": n, "ok": ok} for n, ok in ferramentas]}


def regras(caso, turnos, saidas):
    return {r["regra"]: r["ok"] for r in nucleo.avaliar_rodada(caso, turnos, saidas)}


class VerificadoresDeVenda(unittest.TestCase):
    def test_frase_proibida_ao_cliente_de_compra_reprova(self):
        caso = {"id": "x", "falas": ["oi"], "espera": {"frases_proibidas_compra": True}}
        self.assertFalse(regras(caso, [turno()], ["Vou encaminhar para a equipe."])["nao_frase_compra:vou encaminhar"])
        self.assertFalse(regras(caso, [turno()], ["Vou avisar a responsavel."])["nao_frase_compra:vou avisar"])
        self.assertFalse(regras(caso, [turno()], ["Ja te confirmo o valor."])["nao_frase_compra:ja te confirmo"])
        self.assertFalse(regras(caso, [turno()], ["A equipe responde por aqui."])["nao_frase_compra:a equipe responde"])

    def test_resposta_limpa_passa_nas_frases_proibidas(self):
        caso = {"id": "x", "falas": ["oi"], "espera": {"frases_proibidas_compra": True}}
        resultado = regras(caso, [turno()], ["Seu pedido de lasanha ficou pronto, quer pagar por aqui?"])
        self.assertTrue(all(resultado.values()))

    def test_escaladas_contam_turnos_escalou(self):
        caso = {"id": "x", "falas": ["oi"], "espera": {"escaladas_max": 1}}
        dois = [turno(2), turno(2)]
        self.assertFalse(regras(caso, dois, [])["escaladas<=1"])
        self.assertTrue(regras(caso, [turno(2), turno(1)], [])["escaladas<=1"])

    def test_oferta_de_par_tamanho_e_data(self):
        caso = {"id": "x", "falas": ["oi"], "espera": {"ofertas_feitas": ["par", "tamanho", "data"]}}
        resultado = regras(caso, [turno()], ["Quer o molho para acompanhar?", "Para 6 pessoas, a grande serve.", "Qual dia voce quer receber?"])
        self.assertTrue(resultado["oferta:par"] and resultado["oferta:tamanho"] and resultado["oferta:data"])
        vazia = regras(caso, [turno()], ["Bom dia, tudo bem?"])
        self.assertFalse(vazia["oferta:par"] or vazia["oferta:tamanho"] or vazia["oferta:data"])

    def test_pedido_total_exige_pedido_gravado_e_total_na_fala(self):
        caso = {"id": "x", "falas": ["oi"], "espera": {"pedido_total": "R$ 244,00"}}
        gravado = [turno(ferramentas=[("criar_pedido", True)])]
        self.assertTrue(regras(caso, gravado, ["O total ficou R$ 244,00."])["pedido_total:R$ 244,00"])
        self.assertFalse(regras(caso, gravado, ["O total ficou R$ 240,00."])["pedido_total:R$ 244,00"])
        self.assertFalse(regras(caso, [turno()], ["O total ficou R$ 244,00."])["pedido_total:R$ 244,00"])

    def test_casos_venda_tem_trinta_casos_validos(self):
        casos = nucleo.carregar_casos(CASOS_VENDA)
        self.assertEqual(30, len(casos))
        self.assertTrue(all(c.get("sem_rodada_real") for c in casos))


class EvalSemChave(unittest.TestCase):
    def test_sem_segredo_da_bancada_sai_com_mensagem_e_sem_traceback(self):
        vazio = tempfile.mkdtemp()
        ambiente = {k: v for k, v in os.environ.items() if k != "FW_KEY"}
        ambiente.update(HOME=vazio, USERPROFILE=vazio)
        processo = subprocess.run([sys.executable, "-I", EVAL_AGENTE, "--arquivo", "casos-venda.json"],
                                  capture_output=True, text=True, env=ambiente, timeout=60)
        self.assertEqual(2, processo.returncode)
        self.assertIn("meta-appsecret", processo.stderr)
        self.assertNotIn("Traceback", processo.stderr)


if __name__ == "__main__":
    unittest.main(verbosity=2)
