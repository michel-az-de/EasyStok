using EasyStock.Application.Ports.Output.Persistence;
using EasyStock.Infra.Postgre.Data;

namespace EasyStock.Infra.Postgre.Repositories
{
    public sealed class UsuarioRepository(EasyStockDbContext dbContext) : IUsuarioRepository
    {
        public async Task<Usuario?> GetByIdAsync(Guid id)
        {
            // Pre-auth bypass: este metodo e chamado pelo RefreshTokenUseCase
            // onde o JWT do request pode estar expirado (CurrentTenantId = Guid.Empty)
            // OU pelo token middleware antes do contexto de tenant existir.
            //
            // Dois filtros precisam ser bypassados:
            //   1. EF global query filter (Onda 1.2) — elimina linhas de
            //      UsuarioEmpresa/UsuarioPerfil com EmpresaId != Guid.Empty.
            //   2. RLS Postgres (2026-05-11) — policy tenant_isolation zera
            //      as linhas mesmo com IgnoreQueryFilters.
            //
            // Sem o bypass, navegacoes Empresas/Perfis voltam vazias,
            // ResolveEmpresaIdPadrao retorna null, JWT renovado fica sem
            // a claim "empresaId" e o filtro global zera todas as consultas
            // subsequentes (bug silencioso — telas vem vazias sem erro).
            //
            // Mesmo padrao ja aplicado em GetByEmailAsync (login).
            using (dbContext.UseRowLevelSecurityBypass())
            {
                return await dbContext.Usuarios
                    .AsNoTracking()
                    .IgnoreQueryFilters()
                    .Include(u => u.Empresas)
                    .Include(u => u.Perfis!)
                    .ThenInclude(up => up.Perfil)
                        .ThenInclude(p => p!.Permissoes)
                    .FirstOrDefaultAsync(u => u.Id == id);
            }
        }

        public async Task<IReadOnlyList<Usuario>> GetByIdsAsync(IReadOnlyCollection<Guid> ids)
        {
            if (ids.Count == 0) return [];
            // O mesmo bypass do GetByIdAsync: a conta inteira, com os vínculos e perfis de todas as empresas.
            using (dbContext.UseRowLevelSecurityBypass())
            {
                return await dbContext.Usuarios
                    .AsNoTracking()
                    .IgnoreQueryFilters()
                    .Include(u => u.Empresas)
                    .Include(u => u.Perfis!)
                    .ThenInclude(up => up.Perfil)
                    .Where(u => ids.Contains(u.Id))
                    .AsSplitQuery()
                    .ToListAsync();
            }
        }

        public async Task<Usuario?> GetByEmailAsync(string email)
        {
            // Login precede o contexto de tenant: CurrentTenantId=Guid.Empty e
            // IsSuperAdmin=false durante a autenticacao. O global query filter
            // (Onda 1.2) elimina Perfil/UsuarioPerfil/UsuarioEmpresa com EmpresaId
            // != Guid.Empty, e Perfil com EmpresaId=null tambem cai porque
            // null != Guid.Empty. Sem IgnoreQueryFilters o use case nao consegue
            // resolver nivel/empresa de NINGUEM no login.
            //
            // RLS (2026-05-11): IgnoreQueryFilters sozinho não basta — a policy
            // tenant_isolation no Postgres zera as linhas mesmo com filtro EF
            // desligado. UseRowLevelSecurityBypass emite SET app.bypass_rls=true
            // na conexão pelo SetTenantOnConnectionInterceptor, dando à query
            // de login a visibilidade global que ela precisa antes do JWT existir.
            // #1781: o e-mail é gravado normalizado (Usuario.NormalizarEmail); a busca normaliza o digitado e
            // segue por igualdade, no índice único de Email.
            var normalizado = Usuario.NormalizarEmail(email);
            using (dbContext.UseRowLevelSecurityBypass())
            {
                return await QueryDeLogin().FirstOrDefaultAsync(u => u.Email == normalizado);
            }
        }

        public async Task<IReadOnlyList<Usuario>> ListarPorAliasGmailAsync(string parteLocal)
        {
            var prefixo = parteLocal.Trim().ToLowerInvariant() + "+";
            // Mesmo bypass do GetByEmailAsync: roda antes de existir tenant (#1324).
            using (dbContext.UseRowLevelSecurityBypass())
            {
                return await QueryDeLogin()
                    .Where(u => u.Email.ToLower().StartsWith(prefixo)
                        && (u.Email.ToLower().EndsWith("@gmail.com") || u.Email.ToLower().EndsWith("@googlemail.com")))
                    .OrderBy(u => u.Id)
                    .Take(5)
                    .ToListAsync();
            }
        }

        /// <summary>Usuário com empresas (e nome delas) e perfis com permissões, sem filtro de tenant.</summary>
        private IQueryable<Usuario> QueryDeLogin() =>
            dbContext.Usuarios
                .AsNoTracking()
                .IgnoreQueryFilters()
                .Include(u => u.Empresas)
                    .ThenInclude(ue => ue.Empresa) // carrega Nome da Empresa para ListarEmpresasParaLogin
                .Include(u => u.Perfis!)
                    .ThenInclude(up => up.Perfil)
                        .ThenInclude(p => p!.Permissoes);

        public async Task<(IEnumerable<Usuario> Usuarios, int Total)> GetByEmpresaAsync(Guid empresaId, int page, int pageSize)
        {
            var query = dbContext.Usuarios
                .AsNoTracking()
                .Include(u => u.Empresas!.Where(e => e.EmpresaId == empresaId))
                .Include(u => u.Perfis!.Where(p => p.EmpresaId == empresaId))
                    .ThenInclude(up => up.Perfil)
                .Where(u => u.Empresas!.Any(ue => ue.EmpresaId == empresaId))
                // #2695: a conta interna do sync móvel não é pessoa da equipe.
                .Where(Usuario.NaoEhContaDeSistema);

            var total = await query.CountAsync();
            var usuarios = await query
                .OrderByDescending(u => u.CriadoEm)
                .Skip((page - 1) * pageSize)
                .Take(pageSize)
                .ToListAsync();

            return (usuarios, total);
        }

        public async Task<int> CountByEmpresaAsync(Guid empresaId) =>
            // #2695: a conta interna do sync móvel não ocupa vaga do plano.
            await dbContext.UsuariosEmpresas
                .Where(ue => ue.EmpresaId == empresaId && ue.Ativo)
                .Select(ue => ue.Usuario!)
                .Where(Usuario.NaoEhContaDeSistema)
                .CountAsync();

        public Task AddAsync(Usuario usuario) =>
            dbContext.Usuarios.AddAsync(usuario).AsTask();

        public Task UpdateAsync(Usuario usuario)
        {
            // Entry().State = Modified marks only scalar properties on the root entity.
            // Usuarios.Update() would recursively mark all navigation-property entities
            // (UsuarioEmpresa, UsuarioPerfil) as Modified too — those tables have RLS,
            // so their UPDATEs return 0 rows when called without the bypass scope,
            // causing DbUpdateConcurrencyException on login and other pre-auth flows.
            // #1352: a linha inteira vai, menos SessoesValidasDesde: o modelo (UsuarioConfiguration) manda o EF
            // ignorar a coluna em UPDATE, e o corte só muda por AtualizarSessoesValidasDesdeAsync.
            dbContext.Entry(usuario).State = EntityState.Modified;
            return Task.CompletedTask;
        }

        public Task<SessaoDoUsuario?> ObterSessaoAsync(Guid usuarioId) =>
            // Sem IgnoreQueryFilters e sem bypass de RLS: usuarios não tem EmpresaId (#1352).
            dbContext.Usuarios
                .AsNoTracking()
                .Where(u => u.Id == usuarioId)
                .Select(u => new SessaoDoUsuario(u.Ativo, u.SessoesValidasDesde))
                .FirstOrDefaultAsync();

        public async Task AtualizarUltimoAcessoAsync(Guid usuarioId, DateTime agora) =>
            await dbContext.Usuarios.Where(u => u.Id == usuarioId).ExecuteUpdateAsync(s => s
                .SetProperty(u => u.UltimoAcessoEm, agora).SetProperty(u => u.AlteradoEm, agora));

        public Task<int> AtualizarSessoesValidasDesdeAsync(Guid usuarioId, DateTime desde) =>
            // Sempre trava a linha, inclusive com corte igual/anterior. O login nativo espera essa mesma linha
            // antes de reler o acesso; o valor continua monotônico entre réplicas e revogações concorrentes.
            dbContext.Usuarios
                .Where(u => u.Id == usuarioId)
                .ExecuteUpdateAsync(s => s.SetProperty(u => u.SessoesValidasDesde,
                    u => u.SessoesValidasDesde == null || u.SessoesValidasDesde < desde ? desde : u.SessoesValidasDesde));

        public async Task<bool> ReservarTentativaDeSenhaAsync(Guid usuarioId, DateTime agora)
        {
            // #1781: um UPDATE só, com o limite no WHERE: requisições paralelas se enfileiram na trava da linha e
            // a que chega com a conta já bloqueada altera 0 linhas. LockoutEnd não nulo aqui é bloqueio vencido.
            var bloqueioAte = agora.AddMinutes(Usuario.MinutosDeBloqueio);
            var linhas = await dbContext.Usuarios
                .Where(u => u.Id == usuarioId && (u.LockoutEnd == null || u.LockoutEnd <= agora))
                .ExecuteUpdateAsync(s => s
                    .SetProperty(u => u.FailedLoginAttempts, u => u.LockoutEnd != null ? 1 : u.FailedLoginAttempts + 1)
                    .SetProperty(u => u.LockoutEnd, u =>
                        (u.LockoutEnd != null ? 1 : u.FailedLoginAttempts + 1) >= Usuario.FalhasParaBloquear
                            ? bloqueioAte
                            : (DateTime?)null)
                    .SetProperty(u => u.AlteradoEm, agora));
            return linhas == 1;
        }

        public Task DevolverTentativaDeSenhaAsync(Guid usuarioId) =>
            dbContext.Usuarios
                .Where(u => u.Id == usuarioId && u.FailedLoginAttempts > 0)
                .ExecuteUpdateAsync(s => s
                    .SetProperty(u => u.FailedLoginAttempts, u => u.FailedLoginAttempts - 1)
                    .SetProperty(u => u.LockoutEnd, (DateTime?)null));

        public async Task<IEnumerable<Usuario>> SearchAsync(Guid empresaId, string termo, int maxResults = 20)
        {
            var pattern = PadraoILike.Contendo(termo.Trim());
            return await dbContext.Usuarios
                .AsNoTracking()
                .Where(u => u.Empresas!.Any(ue => ue.EmpresaId == empresaId) &&
                    (EF.Functions.ILike(u.Nome, pattern, PadraoILike.Escape) ||
                     EF.Functions.ILike(u.Email, pattern, PadraoILike.Escape)))
                .OrderBy(u => u.Nome)
                .Take(maxResults)
                .ToListAsync();
        }
    }
}
