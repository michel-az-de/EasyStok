// #4161: diz se uma fala é só conversa de pedido, entrega, pagamento ou cortesia. Serve a uma decisão só: "Ainda sem resposta?" não é restrição
// alimentar quando nenhuma fala da conversa, da cliente ou da loja, pode ser comida, sintoma ou recusa. A lista não fecha, e por isso o que falta
// nela é dúvida, e na dúvida o aviso fica (decisão antiga): palavra que falta aqui deixa a conversa como sempre foi; palavra de comida ou de
// mal-estar posta aqui cala o aviso de quem não pode comer. Na dúvida, não ponha: "leva", "tira", "coloca", "come", "gosto", "molho", "mal",
// "problema", "áudio" e "foto" (ninguém leu o que há neles) ficam de fora de propósito, e do cardápio só entra o nome que não diz o recheio.
const PALAVRAS = new Set(`
eu tu ele ela eles elas nos me te se lhe lhes mim comigo contigo conosco voce voces vc vcs ce ces gente alguem ninguem ngm quem os as um uma uns umas
de do da dos das em no na nos nas num numa por pelo pela pelos pelas para pra pro pras pros ao aos com sem sob sobre ate entre desde ou mas porem pois
porque porq pq que se quando qdo qnd onde aonde como quanto quanta quantos quantas qto qual quais cade esse essa esses essas este esta
estes estas aquele aquela aqueles aquelas nesse nessa neste nesta desse dessa deste desta daquele daquela dele dela deles delas
nele nela meu minha meus minhas seu sua seus suas nosso nossa nossos nossas algum alguma alguns algumas algo todo toda todos todas tudo cada outro outra
outros outras mesmo mesma msm proprio propria tal tanto tanta tao muito muita muitos muitas mto mta mt pouco menos mais demais bem bastante so somente
apenas nao naum num nem nunca nada nenhum nenhuma jamais sim ainda ja agora hoje hj amanha ontem anteontem depois dps antes cedo tarde logo sempre talvez
aqui ali la ca ai assim entao tambem tbm tb alias inclusive enfim afinal realmente devagar rapido rapida rapidinho junto juntos direto direito direitinho
certo certa certinho errado errada correto igual diferente possivel impossivel importante urgente urgencia necessario melhor maior menor perto
oi oie ola opa eai bom boa bons boas dia dias tardes noite noites madrugada blz beleza joia legal otimo otima perfeito perfeita maravilha excelente show
obg obgd valeu vlw grato grata gratidao favor pfv pf pfvr gentileza licenca perdao atencao abraco abracos beijo beijos bjs bj feliz parabens querido querida
amor moco moca amigo amiga amigos amigas senhor senhora sr sra tchau ok okey aham uhum ah eh oh uai ue nossa eita caramba puxa poxa hein ne to ta tava
sera foi fui foram era eram sou somos sao ser seja estar esta estao estou estamos estava estavam estive ter tem tenho temos tinha tive tiver teve tenham
havia ha ir vou vai vao vamos va ia iam iria vir vem vim veio vieram venha viria fazer faz fiz fez fazem facam faria fazendo feito dar deu dou dando dei
deram daria poder posso pode podem podemos poderia poderiam podia pude puder podiam querer quero queria quer queremos querem quis quiser saber sei sabe
sabem sabia soube ver vi viu vejo veja vendo dizer disse diz dizem disseram ouvi ouviu ouvir gostaria gostei gostamos sair sai saiu saindo saio saiam
saira trazer traz trouxe trouxeram cair caiu caindo cai deveria deve devo perder perdi perco mexer parou contar conta conto contei
contato pedir pede peco pedi pediu pedem pedimos
pedido pedidos encomenda encomendas compras entregador entregadores entregue entregues motoboy motoqueiro frete taxa rastreio rastreamento codigo link site
app aplicativo perfil pagina tela botao cadastro senha email numero telefone celular whatsapp whats zap mensagem mensagens msg msgs video print
localizacao atendente atendentes atendimento suporte loja restaurante casa baba cardapio menu preco precos valor valores total pix chave cartao cartaozinho
fidelidade selo credito debito boleto dinheiro grana nota fiscal nf cnpj cpf segue seguem anexo jeito comprovante pagamento pagamentos parcela desconto cupom promocao estorno
reembolso devolucao gratis caro barato predio apto apartamento ap bloco portaria porteiro interfone campainha portao rua avenida av endereco cep
bairro cidade centro regiao zona norte sul leste oeste complemento referencia esquina condominio andar garagem semana semanas mes meses ano anos hora
horas hr hrs hs horario horarios minuto minutos min mins segundo segunda terca quarta quinta sexta sabado sab domingo dom feriado feriados natal reveillon
pascoa carnaval vespera janeiro fevereiro marco abril maio junho julho agosto setembro outubro novembro dezembro almoco almocar janta jantar
zero dois duas tres quatro cinco seis sete oito nove dez doze quinze vinte trinta quarenta cinquenta cem meio meia metade inteiro inteira duzia par
pessoa pessoas pessoal familia mae pai filho filha filhos filhas marido esposa esposo sogra sogro irmao irma tia tio avo neto neta crianca criancas convidado
convidados convidada convidadas cliente clientes chefe colega colegas vizinho vizinha turma equipe novo nova novos novas grande grandes pequeno pequena pequenos
pequenas medio media ultimo ultima proximo proxima primeiro primeira disponivel disponiveis pronto pronta prontos prontas quente frio fria
duvida duvidas ideia motivo pressa engano confusao informacao informacoes info opcao opcoes sugestao tamanho tamanhos quantidade unidade
unidades embalagem embalagens sacola sacolas talher talheres prato pratos forno microondas geladeira freezer aniversario festa evento reuniao empresa
firma escritorio escola viagem aeroporto voo carro moto onibus uber transito chuva tempo previsao novidade novidades noticia noticias retorno resposta
respostas silencio vacuo escuro vaga vagas lugar jeito forma tipo vez vezes caso vergonha chance graca nocao imprevisto antecedencia robo
lasanha lasanhas nhoque nhoques marmita marmitas kit kits porcao porcoes pote potes
encaminhar conferir venceu instante instantes vindo vinda abaixo preparo preferencia
maquina sistema internet wifi wi fi bateria registro registros prejuizo prejuizos demora stress estresse km kg ml reais real
`.trim().split(/\s+/))
// O verbo do dia a dia em qualquer tempo ("mandei", "mandaram", "mandando"). Fora os de comer, sentir, tirar e evitar.
const verbos = (radicais, finais) => new RegExp(`^(?:${radicais.trim().replace(/\s+/g, '|')})(?:${finais})$`)
const VERBOS = [
  verbos(`mand envi cheg chegu entreg entregu deix fic fiqu ach pens lembr lig ligu cham fal esper aguard demor atras busc busqu peg pegu pass pag pagu
compr encomend cancel marc marqu desmarc desmarqu remarc confirm cobr funcion clic cliqu entr acess baix carreg visualiz ajud avis combin agend tent comec
termin acab mud mor trabalh rol sobr convers continu imagin olh precis preocup incomod adiant aceit volt retir troc troqu us and toc toqu anot reclam elogi perdo
desculp agradec obrig brig consult verific pergunt recuper recomend indic guard congel descongel esquent quebr err estorn antecip program consider encontr
jog fech gast deposit parcel digit cadastr assin atualiz inform explic expliqu acompanh localiz gel`,
  'ar|a|am|o|ou|aram|ando|ad[oa]s?|e|em|ei|amos|ava|avam|aria|ariam'),
  verbos('receb respond atend entend vend escolh devolv resolv aparec acontec conhec conhe esquec esque promet',
    'er|e|em|o|co|i|eu|eram|endo|id[oa]s?|a|am|emos'),
  verbos('abr sum exist insist decid consegu consig desist permit', 'ir|e|em|o|i|iu|iram|indo|id[oa]s?|a|am|imos'),
]
const RISO = /^(?:k+j?|(?:ha|he|hi|rs|hue|kk)+h?)$/
const esticada = (palavra) => palavra.replace(/([a-z])\1+$/, '$1') // "oiii", "diaaa"
const conhecida = (palavra) => palavra.length < 30 && (RISO.test(palavra)
  || [palavra, esticada(palavra)].some((p) => PALAVRAS.has(p) || VERBOS.some((verbo) => verbo.test(p))))
// Letra de outro alfabeto e figura que não é rosto, mão ou coração ("🥜🚫") também são dúvida. O 🍝 assina a saudação da loja.
const ESTRANHO = /[^\P{L}a-zªº]|[\u{1F44E}\u{1F645}]|(?![\u{1F600}-\u{1F64F}\u{1F44B}-\u{1F44F}\u{1F493}-\u{1F49F}\u{2764}\u{2705}\u{1F91D}\u{1F914}\u{1F917}\u{1F970}\u{1F97A}\u{1F35D}])\p{Extended_Pictographic}/u
// Só com palavras conhecidas também se recusa: "ela não pode", "não dá pra mim", "nada de nhoque", "dá pra fazer sem?".
// Com um destes verbos depois, a recusa é dele e não diz nada do prato. Os outros ficam na dúvida: "não pode pedir tudo".
const OUTRO_VERBO = String.raw`(?!\s+(?:pra\s+)?(?:esperar|aguardar|pagar|abrir|acessar|cancelar|atrasar|falar|atender|sair|buscar)\b)`
const NEGA = /\b(?:n|nao|naum|num|nem|nunca|nada|nenhuma?|jamais|ninguem|ngm|so|zero|menos)\b/
const RECUSA = new RegExp([
  String.raw`\b(?:posso|pod\w*|pud\w*|consig\w*|conseg\w*|quero|queremos|dou|dar|rola)\b${OUTRO_VERBO}`,
  String.raw`\b(?:n|nao|naum|num|nem|nunca|so)\s+(?:[ms]e\s+)?(?:como|da)\b${OUTRO_VERBO}`,
  String.raw`\bel[ae]s?\s+(?:n|nao|naum|num|nem|nunca)\b`,
  String.raw`\b(?:lasanhas?|nhoques?|marmitas?|kits?|porc(?:ao|oes)|potes?)\b`,
].join('|'))
const SEM_NADA = /\bsem\s*(?:$|[^\w\s])/

// `texto` já vem sem acento e em minúscula.
export function soFalaDoDiaADia(texto) {
  const limpo = texto.replace(/https?:\/\/\S+|\bsem problemas?\b|\bso isso\b|\bisso (?:mesmo|msm|ai)\b|\bconfirmo isso\b/g, ' ')
  if (ESTRANHO.test(limpo) || SEM_NADA.test(limpo)) return false
  if (limpo.split(/[.!?;\n]+/).some((oracao) => NEGA.test(oracao) && RECUSA.test(oracao))) return false
  return (limpo.match(/[a-z]{2,}/g) ?? []).every(conhecida)
}
