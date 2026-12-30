// #4133: o envio com a pessoa em outra tela e os avisos da ficha (R8 a R12), da prova-4133-clientes-navegador.mjs, num processo próprio (teto de tempo por arquivo no CI).
// PLAYWRIGHT_MODULE: é por este nome que o rodar-provas.mjs sabe que a prova é de navegador.
process.env.PARTE_4133 = 'conferencia'
await import('./prova-4133-clientes-navegador.mjs')
