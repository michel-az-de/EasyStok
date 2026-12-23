import { chamarApi } from './cliente'

// F1.10 (#3866): conexão da loja com o iFood. A API responde `data: null` se nunca conectou.
const ROTA = '/api/conexoes/ifood'
export const obterConexaoIfood = () => chamarApi(ROTA)
export const conectarIfood = (identificadorExterno) => chamarApi(ROTA, { metodo: 'PUT', corpo: { identificadorExterno } })
export const testarIfood = () => chamarApi(`${ROTA}/testar`, { metodo: 'POST' })
export const desconectarIfood = () => chamarApi(ROTA, { metodo: 'DELETE' })
