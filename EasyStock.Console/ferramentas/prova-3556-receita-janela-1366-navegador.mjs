/* eslint-disable no-console */
// #3556: a janela da receita a 1366 px. As cenas e os helpers estão em apoio-3556-janela.mjs.
import { executar } from './apoio-3556-janela.mjs'

await executar({ larguras: [[1366, 768]] })
