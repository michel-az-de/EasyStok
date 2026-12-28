import {
  AlarmClock,
  Archive, ArrowDown, ArrowDownToLine, ArrowLeft, ArrowLeftRight, ArrowRight, ArrowUp, ArrowUpDown, Ban, Bell, BellOff, BellPlus, Bike, BookOpen, Bot, Building2,
  Calendar, CalendarClock, Camera, Car, ChartColumn, ChartLine, Check, ChefHat, ChevronDown, ChevronRight, ChevronUp, CircleCheck, CircleQuestionMark, CircleX,
  ClipboardList, Clock, CookingPot, Copy, CreditCard, DollarSign, Download, EllipsisVertical, ExternalLink, Eye, EyeOff,
  FileText, FlaskConical, FolderOpen, Frown, Gift, Globe, GripVertical, Hand, History, Hourglass, House, Image, Inbox,
  Landmark, LayoutDashboard, LayoutTemplate, Lightbulb, Link, ListFilter, Lock, LogOut, Mail, MapPin, Menu, MoveHorizontal,
  Maximize2, Meh, MessageSquareText, MessageSquareWarning, Mic, Minimize2, Minus, Monitor, Moon, NotepadText, Package,
  PanelLeft, PanelRight, Paperclip, Pause, Pencil, Phone, PictureInPicture2, Play, Plug, Plus, Printer, Radio, Receipt,
  RefreshCw, ScrollText, Search, SendHorizontal, Settings, ShoppingCart, ShoppingCartPlus, SlidersHorizontal, Smartphone, Smile, Soup, Sparkles, Star, Sticker,
  StickyNote, Sun, Sunset, Tag, Target, Thermometer, ThumbsDown, ThumbsUp, Trash, TriangleAlert, Truck, Undo2, UserRound,
  UserRoundCog, UserRoundPlus, Users, VolumeX, X, Zap,
  createLucideIcon,
} from 'lucide-react'
import css from './Icone.module.css'

// Fachada fina sobre o `lucide-react` (#2145, plano balcao-ux seção 3.2): quem chama
// continua pedindo `<Icone nome="..." />` e este arquivo traduz a chave para o
// componente do Lucide. Cada ícone entra por import nomeado, então o build leva só os
// desenhos listados aqui; o pacote é empacotado no bundle, sem CDN (a política de
// conteúdo do host bloqueia imagem de fora). Traço de 1,75 no grid de 24, pontas e
// junções arredondadas, e tamanho em `em` para o ícone crescer junto com o texto
// quando a pessoa aumenta a fonte do sistema.
//
// Uma chave, um sentido: apelidos antigos (`lupa`/`search`, `fechar`/`x`,
// `mais`/`plus`, `panela`/`cooking-pot`, `pega`/`grip-vertical`) apontam para o mesmo
// ícone. Chave nova só entra aqui; `ferramentas/verificar-gramatica.mjs` reprova
// chave usada no código que não esteja neste dicionário.

// Traço próprio, só para o que o Lucide não tem: logotipos de canal. O Lucide 1.x
// retirou os ícones de marca, e o cliente reconhece o canal pelo glifo. Passam pelo
// mesmo `createLucideIcon` para herdar traço, pontas e atributos dos demais.
const proprio = (nome, d) => createLucideIcon(nome, [['path', { d, key: nome }]])

const PROPRIOS = {
  whatsapp: proprio('whatsapp', 'M3 21l1.7-4.9A9 9 0 1 1 8 19.6L3 21ZM9 8.5c0 3.3 3.2 6.5 6.5 6.5l1.5-1.5-2-1.2-1 1a4.5 4.5 0 0 1-2.8-2.8l1-1-1.2-2L9 8.5Z'),
  instagram: proprio('instagram', 'M7 3h10a4 4 0 0 1 4 4v10a4 4 0 0 1-4 4H7a4 4 0 0 1-4-4V7a4 4 0 0 1 4-4ZM12 16a4 4 0 1 0 0-8 4 4 0 0 0 0 8ZM17.5 6.5h.01'),
}

const ICONES = {
  // Conceitos da tabela 3.2 do plano: a chave antiga passa a desenhar o ícone do conceito.
  settings: Settings,
  lupa: Search, search: Search, busca: Search,
  'list-filter': ListFilter,
  ellipsis: EllipsisVertical, 'ellipsis-vertical': EllipsisVertical,
  'arrow-left': ArrowLeft,
  'arrow-right': ArrowRight,
  fechar: X, x: X,
  anexo: Paperclip,
  enviar: SendHorizontal,
  mic: Mic,
  archive: Archive,
  'user-plus': UserRoundPlus,
  nota: StickyNote,
  ficha: UserRound,
  cardapio: BookOpen,
  moto: Bike,
  bicicleta: Bike, // #4069: Entregas no topo do Atendimento.
  monitor: Monitor, celular: Smartphone,
  carro: Car,
  'circle-check': CircleCheck,
  'log-out': LogOut,
  relogio: Clock, despertador: AlarmClock,
  'calendar-clock': CalendarClock, 'file-text': FileText,
  sparkles: Sparkles,
  ajuda: CircleQuestionMark,

  // Atendimento e conversa.
  // Mensagem automática do sistema (#4026): o robô; a engrenagem fica só para Configurações.
  robo: Bot,
  balcao: Inbox, inbox: Inbox,
  conversa: MessageSquareText, respostas: MessageSquareText,
  'message-square-warning': MessageSquareWarning,
  raio: Zap,
  modelo: LayoutTemplate,
  imagem: Image,
  figurinha: Sticker,
  camera: Camera,
  email: Mail,
  phone: Phone,
  link: Link,
  copy: Copy,
  hand: Hand,
  dica: Lightbulb,
  termometro: Thermometer,
  'thumbs-up': ThumbsUp, 'thumbs-down': ThumbsDown,
  smile: Smile, meh: Meh, frown: Frown,
  globo: Globe,

  // Pedido, cobrança, cozinha e entrega.
  'dollar-sign': DollarSign,
  'credit-card': CreditCard,
  'shopping-cart': ShoppingCart, 'pedido-novo': ShoppingCartPlus,
  package: Package,
  panela: CookingPot, 'cooking-pot': CookingPot,
  house: House,
  'map-pin': MapPin,
  // #2418: carro de entrega (viagem vazia) e o fim da tarde (janela da tarde).
  caminhao: Truck,
  printer: Printer,
  'flask-conical': FlaskConical,
  hourglass: Hourglass,
  historico: History,
  // #2258 (A1, G2): um ícone por tela do Financeiro e de Configurações (componentes/iconesDoConsole.js).
  'folha-cardapio': NotepadText,
  'grafico-barras': ChartColumn, 'grafico-linha': ChartLine,
  recibo: Receipt, entrada: ArrowDownToLine, extrato: ScrollText,
  etiqueta: Tag, alvo: Target,
  usuarios: Users, plug: Plug, canal: Radio,
  // Uma coisa, um ícone: Cadastros, Fornecedores, Contas bancárias, Usuários e Produção dividiam o desenho com outro sentido.
  pasta: FolderOpen, empresa: Building2, banco: Landmark, acesso: UserRoundCog, chapeu: ChefHat, prato: Soup,
  agenda: Calendar, planejamento: ClipboardList,

  // Estado e confirmação.
  check: Check,
  alerta: TriangleAlert,
  bloqueio: Ban,
  lock: Lock, olho: Eye, 'olho-fechado': EyeOff,
  'circle-x': CircleX,
  bell: Bell, 'bell-off': BellOff, 'bell-plus': BellPlus, 'volume-x': VolumeX,
  estrela: Star,
  presente: Gift,

  // Ações genéricas.
  mais: Plus, plus: Plus,
  menos: Minus,
  lapis: Pencil,
  lixeira: Trash,
  'undo-2': Undo2,
  'refresh-cw': RefreshCw,
  download: Download,
  'external-link': ExternalLink,
  play: Play, pause: Pause,
  sun: Sun, sunset: Sunset, moon: Moon,

  // Navegação e ordem.
  'arrow-up': ArrowUp,
  'arrow-down': ArrowDown,
  'arrow-up-down': ArrowUpDown,
  'chevron-up': ChevronUp, 'chevron-down': ChevronDown, 'chevron-right': ChevronRight,
  painel: LayoutDashboard, menu: Menu, ajustar: SlidersHorizontal,

  // Painéis reposicionáveis do Balcão (#1806).
  ampliar: Maximize2,
  reduzir: Minimize2,
  trocarLado: ArrowLeftRight,
  largura: MoveHorizontal,
  ocultoNoSite: EyeOff,
  encaixarEsquerda: PanelLeft,
  encaixarDireita: PanelRight,
  solto: PictureInPicture2,
  pega: GripVertical, 'grip-vertical': GripVertical,

  ...PROPRIOS,
}

// #2185 (R03): quatro degraus, sempre o mesmo vocabulário. 16 vai junto de texto de 13 a 15 px (selo,
// linha de contexto, item de lista); 20 é o do controle (padrão do Botao e do BotaoIcone); 24 é o de
// destaque de região (trilho, Vazio compacto); 32 é o de tile e de estado vazio. O `tamanho` aceita o
// número ou o nome do degrau; fora da escala, só o aviso de desenvolvimento reclama.
export const TAMANHOS_DE_ICONE = Object.freeze({ pequeno: 16, medio: 20, grande: 24, destaque: 32 })
const ESCALA = new Set(Object.values(TAMANHOS_DE_ICONE))

// Sem `tamanho`, o ícone acompanha a fonte do pai (era 1.15em) e encaixa no degrau mais próximo
// (16, 20 ou 24): ninguém fica com 17,25 px ao lado de um texto de 15.
export function Icone({ nome, tamanho, rotulo, className }) {
  const Desenho = ICONES[nome]
  if (!Desenho) return null
  const medida = TAMANHOS_DE_ICONE[tamanho] ?? tamanho
  if (import.meta.env?.DEV && typeof medida === 'number' && !ESCALA.has(medida)) {
    // oxlint-disable-next-line no-console -- aviso só de desenvolvimento.
    console.warn(`Icone "${nome}" com ${medida}px: a escala é ${[...ESCALA].join(', ')}.`)
  }
  const classes = [css.icone, medida === undefined ? css.acompanha : '', className].filter(Boolean).join(' ')
  return (
    <Desenho
      className={classes}
      size={typeof medida === 'number' ? `${medida}px` : medida}
      strokeWidth={1.75}
      role={rotulo ? 'img' : 'presentation'}
      aria-label={rotulo}
      aria-hidden={rotulo ? undefined : 'true'}
    />
  )
}
