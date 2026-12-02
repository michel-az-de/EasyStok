/* eslint-disable no-console */
// #3556: a janela da receita a 1366 px. As cenas e os helpers estão em apoio-3556-janela.mjs.
// PLAYWRIGHT_MODULE: o rodar-provas reconhece prova de navegador por esse texto e lhe passa o Vite compartilhado em CONSOLE_URL.
import { executar } from './apoio-3556-janela.mjs'

await executar({ larguras: [[1366, 768]] })
