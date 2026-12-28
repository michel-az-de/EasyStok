// No celular aparece só o começo do texto (`curto`); o resto continua no nome lido em voz alta.
export const RotuloCurto = ({ curto, children }) => curto ? <span>{curto}<span className="sr-no-celular">{children.slice(curto.length)}</span></span> : children
