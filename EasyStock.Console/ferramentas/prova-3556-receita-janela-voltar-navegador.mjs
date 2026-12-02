/* eslint-disable no-console */
// #3556: entrada direta em Receitas (390 e 1366), só consulta e Alt+Seta no Chrome instalado. As cenas e os helpers estão em apoio-3556-janela.mjs.
import { executar } from './apoio-3556-janela.mjs'

await executar({ direta: [[390, 844], [1366, 768]], consulta: true, comChrome: true })
