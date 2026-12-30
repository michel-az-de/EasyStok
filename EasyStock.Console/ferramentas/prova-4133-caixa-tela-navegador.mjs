// #4133: a conta recolhida, o "?" do topo e as dicas do Ritmo do dia, da prova-4133-caixa-navegador.mjs, num processo próprio (teto de tempo por arquivo no CI).
// PLAYWRIGHT_MODULE: é por este nome que o rodar-provas.mjs sabe que a prova é de navegador.
process.env.PARTE_4133 = 'tela'
await import('./prova-4133-caixa-navegador.mjs')
