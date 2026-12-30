// #4124: a agenda e as buscas (P15, P18 e P19) da prova-4124-novo-pedido-navegador.mjs, num processo próprio por causa do teto de 180 s por arquivo.
// PLAYWRIGHT_MODULE: é por este nome que o rodar-provas.mjs sabe que a prova é de navegador.
process.env.PARTE_4124 = 'busca'
await import('./prova-4124-novo-pedido-navegador.mjs')
