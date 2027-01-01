// #4161: diz se TUDO o que a cliente escreveu é conversa de pedido, entrega, pagamento ou cortesia. Serve a uma decisão só: "Ainda sem resposta?"
// não é restrição alimentar quando nada na conversa pode ser comida, sintoma ou recusa. A lista não fecha, e por isso o que falta nela é dúvida,
// e na dúvida o aviso fica (decisão antiga): palavra que falta aqui deixa a conversa como sempre foi; palavra de comida ou de mal-estar posta aqui
// cala o aviso de quem não pode comer. Na dúvida, não ponha: "leva", "tira", "coloca", "come", "gosto", "molho", "mal" e "áudio" (ninguém leu o
// que ele diz) ficam de fora de propósito.
const PRATOS = 'lasanhas? nhoques? marmitas? kits? porcao porcoes potes?'.replaceAll(' ', '|')
const PALAVRAS = new Set(`
eu tu ele ela eles elas nos me te se lhe lhes mim comigo contigo conosco voce voces vc vcs ce ces gente alguem ninguem ngm quem os as um uma uns umas
de do da dos das em no na nos nas num numa por pelo pela pelos pelas para pra pro pras pros ao aos com sem sob sobre ate entre desde ou mas porem pois
porque porq pq que se quando qdo qnd onde aonde como quanto quanta quantos quantas qto qual quais cade isso isto aquilo esse essa esses essas este esta
estes estas aquele aquela aqueles aquelas nisso nisto disso disto nesse nessa neste nesta desse dessa deste desta daquele daquela dele dela deles delas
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
saira levar levo levei levou trazer traz trouxe trouxeram cair caiu caindo cai deveria deve devo perder perdi perco mexer parou contar conta conto contei
contato pedir pede peco pedi pediu pedem pedimos
pedido pedidos encomenda encomendas compras entregador entregadores entregue entregues motoboy motoqueiro frete taxa rastreio rastreamento codigo link site
app aplicativo perfil pagina tela botao cadastro senha email numero telefone celular whatsapp whats zap mensagem mensagens msg msgs foto fotos video print
localizacao atendente atendentes atendimento suporte loja restaurante casa baba cardapio menu preco precos valor valores total pix chave cartao cartaozinho
fidelidade selo credito debito boleto dinheiro grana nota fiscal nf cnpj cpf segue seguem anexo jeito comprovante pagamento pagamentos parcela desconto cupom promocao estorno
reembolso devolucao gratis caro cara barato predio apto apartamento ap bloco portaria porteiro interfone campainha portao rua avenida av endereco cep
bairro cidade centro regiao zona norte sul leste oeste complemento referencia esquina condominio andar garagem semana semanas mes meses ano anos hora
horas hr hrs hs horario horarios minuto minutos min mins segundo segunda terca quarta quinta sexta sabado sab domingo dom feriado feriados natal reveillon
pascoa carnaval vespera janeiro fevereiro marco abril maio junho julho agosto setembro outubro novembro dezembro almoco almocar janta jantar
zero dois duas tres quatro cinco seis sete oito nove dez doze quinze vinte trinta quarenta cinquenta cem meio meia metade inteiro inteira duzia par
pessoa pessoas pessoal familia mae pai filho filha filhos filhas marido esposa esposo sogra sogro irmao irma tia tio avo neto neta crianca criancas convidado
convidados convidada convidadas cliente clientes chefe colega colegas vizinho vizinha turma equipe novo nova novos novas grande grandes pequeno pequena pequenos
pequenas medio media ultimo ultima proximo proxima primeiro primeira disponivel disponiveis pronto pronta prontos prontas quente frio fria
duvida duvidas ideia motivo problema problemas pressa engano confusao informacao informacoes info opcao opcoes sugestao tamanho tamanhos quantidade unidade
unidades embalagem embalagens sacola sacolas talher talheres prato pratos comida forno microondas geladeira freezer aniversario festa evento reuniao empresa
firma escritorio escola viagem aeroporto voo carro moto onibus uber transito chuva tempo previsao novidade novidades noticia noticias retorno resposta
respostas silencio vacuo escuro vaga vagas lugar coisa coisas jeito forma tipo vez vezes caso vergonha chance graca nocao imprevisto antecedencia robo
maquina sistema internet wifi wi fi bateria registro registros prejuizo prejuizos demora stress estresse km kg ml reais real
`.trim().split(/\s+/))
// O verbo do dia a dia em qualquer tempo ("mandei", "mandaram", "mandando"). Fora os de comer, sentir, tirar, trocar por e evitar.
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
// Letra de outro alfabeto e figura que não é rosto, mão ou coração ("🥜🚫") também são dúvida.
const ESTRANHO = /[^\P{L}a-zªº]|(?![\u{1F600}-\u{1F64F}\u{1F44B}-\u{1F44F}\u{1F493}-\u{1F49F}\u{2764}\u{2705}\u{1F91D}\u{1F914}\u{1F917}\u{1F970}\u{1F97A}])\p{Extended_Pictographic}/u
// O nome do prato, da rua e da pessoa: "2 lasanhas de frango e 1 de berinjela", "rua das Acácias", "meu nome é Ana Lima".
const MOLDES = new RegExp([
  `\\b(?:\\d+|uma?s?|dois|duas|tres|quatro|cinco|seis|outr[oa]s?|${PRATOS})\\s+(?:de|do|da|ao|a|com)\\s+[a-z]+(?:\\s+(?:e|com|ao)\\s+[a-z]+)?`,
  '\\b(?:rua|avenida|av|alameda|travessa|praca|estrada|vila|jardim|bairro)\\s+[a-z]+(?:\\s+(?!e\\b)[a-z]+){0,3}',
  '\\b(?:nome\\s+e|me\\s+chamo|aqui\\s+e\\s+[oa])\\s+[a-z]+(?:\\s+[a-z]+)?',
  '\\btirar\\s+(?:um[ao]s?\\s+)?duvidas?',
  `\\b(?:${PRATOS})\\b`,
].join('|'), 'g')
// Com uma destas na oração, o nome do prato volta a ser dúvida: "não quero lasanha de camarão", "nhoque de queijo me dá problema".
const RESSALVA = /\b(?:n|nao|naum|num|nem|nunca|nada|nenhuma?|jamais|ninguem|ngm|sem|zero|menos|mim|problemas?|me\s+(?:da|deu|faz|fez))\b/
// Só com palavras conhecidas também se recusa o que a loja disse: "isso eu não posso", "não como", "não posso com nhoque", "isso me dá problema".
const ISSO = '(?:n|d)?(?:isso|isto|ess[ea]s?|est[ea]s?)'
const RECUSA = new RegExp(`\\b(?:n|nao|naum|num)\\s+(?:posso|pode|podemos|podem|consigo|quero|como|me\\s+dou)(?=\\s*(?:$|[^\\s\\w]|(?:com|${ISSO}|nada|nem|d[aeo]s?|mesmo)\\b))`
  + `|\\b${ISSO}\\s[^.!?;\\n]*\\b(?:mim|problemas?|me\\s+(?:da|deu|faz|fez))\\b|\\bproblemas?\\s+com\\s+${ISSO}\\b`)

// `texto` já vem sem acento e em minúscula, com as falas separadas por ponto.
export function soFalaDoDiaADia(texto) {
  const limpo = texto.replace(/https?:\/\/\S+/g, ' ')
  if (ESTRANHO.test(limpo) || RECUSA.test(limpo)) return false
  return limpo.split(/[.!?;\n]+/).every((oracao) => {
    const resto = RESSALVA.test(oracao) ? oracao : oracao.replace(MOLDES, ' ')
    return (resto.match(/[a-z]{2,}/g) ?? []).every(conhecida)
  })
}
