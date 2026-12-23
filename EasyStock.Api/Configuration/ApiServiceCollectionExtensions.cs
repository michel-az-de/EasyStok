using EasyStock.Api.Authorization;
using EasyStock.Api.Observability;
using EasyStock.Api.Observability.HealthChecks;
using EasyStock.Api.Observability.Logging;
using EasyStock.Application.Ports.Output.Observability;
using EasyStock.Application.Ports.Output.Storage;
using EasyStock.Infra.Async.Storage;
using EasyStock.Observabilidade;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.IdentityModel.Tokens;
using Npgsql;
using EasyStock.Infra.Integrations.DependencyInjection;
using OpenTelemetry.Metrics;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;
using System.Text;
using System.Threading.RateLimiting;

namespace EasyStock.Api.Configuration;

/// <summary>
/// Extension methods that group related DI registrations, keeping Program.cs focused
/// on startup orchestration rather than service wiring detail.
/// </summary>
public static class ApiServiceCollectionExtensions
{
    // ── Swagger ──────────────────────────────────────────────────────────────

    public static IServiceCollection AddEasyStockSwagger(this IServiceCollection services)
    {
        services.AddSwaggerGen(c =>
        {
            // ── Single API document (idioma pt-BR — único do produto) ────────
            c.SwaggerDoc("v1", SwaggerConfiguration.Info);

            // ── Security ──────────────────────────────────────────────────────
            c.AddSecurityDefinition("Bearer", SwaggerConfiguration.BearerScheme);
            c.AddSecurityRequirement(SwaggerConfiguration.BearerRequirement);

            // ── Annotations ───────────────────────────────────────────────────
            c.EnableAnnotations();

            // ── XML comments ──────────────────────────────────────────────────
            SwaggerXmlExtensions.IncludeXmlComments(c);

            // ── Schema & operation filters ────────────────────────────────────
            c.SchemaFilter<SchemaExamplesFilter>();
            c.OperationFilter<GetOperationExamplesFilter>();
            c.DocumentFilter<TagDescriptionsDocumentFilter>();

            // ── Use fully-qualified names to avoid schema conflicts ───────────
            c.CustomSchemaIds(type => type.FullName?.Replace('+', '.'));

            // ── Order operations alphabetically by path ───────────────────────
            c.OrderActionsBy(api => $"{api.GroupName}_{api.RelativePath}");
        });

        return services;
    }

    // ── Authentication / Authorization ───────────────────────────────────────

    public static IServiceCollection AddEasyStockAuth(this IServiceCollection services, IConfiguration configuration)
    {
        var jwtKey = configuration[ConfigurationKeys.JwtSecretKey]
            ?? throw new InvalidOperationException(
                "Jwt:SecretKey não configurado. Defina a variavel de ambiente 'Jwt__SecretKey' ou configure appsettings.Development.json.");

        var jwtIssuer = configuration[ConfigurationKeys.JwtIssuer]
            ?? throw new InvalidOperationException(
                "Jwt:Issuer não configurado. Sem ele, todos os tokens JWT serão rejeitados em produção.");

        var jwtAudience = configuration[ConfigurationKeys.JwtAudience]
            ?? throw new InvalidOperationException(
                "Jwt:Audience não configurado. Sem ele, todos os tokens JWT serão rejeitados em produção.");

        services.AddHttpContextAccessor();
        services.AddScoped<ICurrentUserAccessor, CurrentUserAccessor>();
        services.AddScoped<Microsoft.AspNetCore.Authorization.IAuthorizationHandler, ModuloAuthorizationHandler>();
        services.AddScoped<Microsoft.AspNetCore.Authorization.IAuthorizationHandler, PermissaoAuthorizationHandler>();
        services.AddScoped<AdminAuditService>();
        services.AddScoped<GeradorNotificacoesAutomaticas>();
        services.AddSingleton<EasyStock.Api.Services.Impressao.PedidoImpressoHtml>(); // S49: impresso do pedido
        services.AddSingleton<EasyStock.Api.Services.Impressao.ComandaHtml>(); // S52: comanda de cozinha
        services.AddSingleton<EasyStock.Api.Services.Impressao.ResumoAtendimentoHtml>(); // #1839: resumo do atendimento
        // #3017: balão 1 da cobrança Pix = PNG do impresso. Sem Impressao:Renderizador:Url nada disso entra e a conversa segue como hoje.
        if (!string.IsNullOrWhiteSpace(configuration[EasyStock.Infra.Async.Pdf.GotenbergRenderizadorHtml.ChaveUrl]))
        {
            services.AddScoped<EasyStock.Application.Ports.Output.Impressao.IImpressoDoPedido, EasyStock.Api.Services.Impressao.ImpressoDoPedidoApi>();
            services.AddScoped<EasyStock.Application.Services.Atendimento.PublicadorImpressoPedido>();
        }
        services.AddScoped<EasyStock.Api.Services.IJwtTokenService, JwtTokenService>();
        services.AddScoped<EasyStock.Application.Ports.Output.IJwtTokenService>(sp =>
            sp.GetRequiredService<EasyStock.Api.Services.IJwtTokenService>());

        // #1352: sessão revogável. O validador roda no OnTokenValidated do JwtBearer e no laço do SSE.
        services.AddScoped<EasyStock.Api.Authentication.ValidadorSessaoUsuario>();

        services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
            .AddJwtBearer(options =>
            {
                // Desabilita o remap legacy de claims do JWT (sub -> nameidentifier, etc).
                // Sem isso, CurrentUserAccessor.FindFirstValue("sub") retorna null porque
                // o handler renomeia "sub" para ClaimTypes.NameIdentifier por default.
                options.MapInboundClaims = false;

                options.TokenValidationParameters = new TokenValidationParameters
                {
                    ValidateIssuer           = true,
                    ValidateAudience         = true,
                    ValidateLifetime         = true,
                    ValidateIssuerSigningKey  = true,
                    ValidIssuer              = jwtIssuer,
                    ValidAudience            = jwtAudience,
                    IssuerSigningKey         = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(jwtKey)),
                    NameClaimType            = "sub",
                    RoleClaimType            = "nivel"
                };

                // #1352: o JWT passa a ser revogável. Token emitido antes do corte de sessão do usuário, ou de
                // conta inativa, falha aqui com 401; Auth:SessoesRevogaveis=false desliga a checagem.
                options.Events = new JwtBearerEvents
                {
                    OnTokenValidated = EasyStock.Api.Authentication.SessaoRevogavel.AoValidarTokenAsync,
                };
            })
            .AddInternalCronJobScheme(configuration)
            // S20: bridge de impressão (X-Impressao-Api-Key), só nas rotas da policy ImpressaoFila.
            .AddImpressaoApiKeyScheme(configuration)
            // #3599: deck Ulanzi (X-Painel-Deck-Api-Key), só na rota da policy PainelDeck.
            .AddPainelDeckApiKeyScheme(configuration);

        services.AddAuthorization(opts =>
        {
            opts.AddPolicy("SuperAdmin", p => p.RequireClaim("nivel", "SuperAdmin"));
            opts.AddPolicy("Admin",    p => p.RequireClaim("nivel", "SuperAdmin", "Admin"));
            opts.AddPolicy("Gerente",  p => p.RequireClaim("nivel", "SuperAdmin", "Admin", "Gerente"));
            opts.AddPolicy("Operador", p => p.RequireClaim("nivel", "SuperAdmin", "Admin", "Gerente", "Operador"));
            // #1508: permissão fina pelo perfil (explícito ou fallback do nível), não só o nível.
            opts.AddPolicy(PoliticasPermissao.VisualizarRelatorios, p => p.RequireAuthenticatedUser()
                .AddRequirements(new PermissaoRequirement(Permissao.VisualizarRelatorios)));
            opts.AddInternalCronJobPolicy();
            opts.AddImpressaoFilaPolicy();
            opts.AddPainelDeckPolicy();
        });

        return services;
    }

    // ── CORS ─────────────────────────────────────────────────────────────────

    public static IServiceCollection AddEasyStockCors(
        this IServiceCollection services,
        IConfiguration configuration,
        IWebHostEnvironment environment)
    {
        services.AddCors(options =>
        {
            options.AddDefaultPolicy(policy =>
            {
                var allowedOrigins = configuration.GetSection(ConfigurationKeys.CorsAllowedOrigins).Get<string[]>();
                if (allowedOrigins is { Length: > 0 })
                    policy.WithOrigins(allowedOrigins).AllowAnyHeader().AllowAnyMethod();
                else if (environment.IsDevelopment())
                {
                    Serilog.Log.Warning("⚠️  CORS AllowAnyOrigin ativo — não use em produção!");
                    policy.AllowAnyOrigin().AllowAnyHeader().AllowAnyMethod();
                }
                else
                    throw new InvalidOperationException(
                        "Cors:AllowedOrigins é obrigatório em produção. Configure a secao 'Cors:AllowedOrigins' no appsettings ou via variavel de ambiente.");
            });
        });

        return services;
    }

    // ── Rate Limiting ─────────────────────────────────────────────────────────

    public static IServiceCollection AddEasyStockRateLimit(this IServiceCollection services)
    {
        services.AddRateLimiter(options =>
        {
            options.AddFixedWindowLimiter("ai", limiter =>
            {
                limiter.PermitLimit = 10;
                limiter.Window = TimeSpan.FromMinutes(1);
                limiter.QueueProcessingOrder = QueueProcessingOrder.OldestFirst;
                limiter.QueueLimit = 2;
            });

            options.AddFixedWindowLimiter("geral", limiter =>
            {
                limiter.PermitLimit = 200;
                limiter.Window = TimeSpan.FromMinutes(1);
                limiter.QueueProcessingOrder = QueueProcessingOrder.OldestFirst;
                limiter.QueueLimit = 20;
            });

            // Onda 7 — Rate limit pra endpoints mobile anônimos.
            // Cobre: GET /api/mobile/version, POST /api/mobile/devices/pair,
            // POST /api/mobile/diagnostics/errors. Particionado por IP pra
            // evitar abuso (tentativa de adivinhar pairing code, flood).
            // Limites generosos pra não atrapalhar uso legítimo (PWA pinga
            // version no boot a cada reload).
            // Recibos em fila de aparelhos na mesma rede. O cadastro continua limitado separadamente.
            options.AddPolicy("mobile-push-receipts", context =>
                RateLimitPartition.GetFixedWindowLimiter(
                    context.Connection.RemoteIpAddress?.ToString() ?? "anon",
                    _ => new FixedWindowRateLimiterOptions
                    { PermitLimit = 120, Window = TimeSpan.FromMinutes(1), QueueLimit = 0 }));
            options.AddPolicy("mobile-anonymous", context =>
            {
                var partitionKey = context.Connection.RemoteIpAddress?.ToString() ?? "anon";
                return RateLimitPartition.GetFixedWindowLimiter(
                    partitionKey,
                    _ => new FixedWindowRateLimiterOptions
                    {
                        PermitLimit = 30,
                        Window = TimeSpan.FromMinutes(1),
                        QueueProcessingOrder = QueueProcessingOrder.OldestFirst,
                        QueueLimit = 5
                    });
            });

            // Rate limit para endpoints sensíveis de autenticação (login,
            // forgot/reset password). Particionado por IP do cliente para dificultar
            // brute-force e spam de contas. O IP real volta a ser confiavel apos o fix do
            // ForwardedHeaders (Program.cs) + repasse de X-Forwarded-For pelos BFFs Web/Admin;
            // antes disso TODOS colapsavam no IP do container e 10/min travava o login geral.
            options.AddPolicy("auth", context =>
            {
                var partitionKey = context.Connection.RemoteIpAddress?.ToString() ?? "anon";
                return RateLimitPartition.GetFixedWindowLimiter(
                    partitionKey,
                    _ => new FixedWindowRateLimiterOptions
                    {
                        PermitLimit = 20,
                        Window = TimeSpan.FromMinutes(1),
                        QueueProcessingOrder = QueueProcessingOrder.OldestFirst,
                        QueueLimit = 0
                    });
            });

            // Refresh de token NAO e vetor de brute-force (exige um refresh token valido) e
            // e chamado com frequencia pelos handlers de sessao dos BFFs (restore + retry em
            // 401). Mante-lo no balde "auth" de login fazia o refresh esfomear o login -> 429
            // (incidente login-admin). Balde proprio e generoso, particionado por IP real.
            options.AddPolicy("auth-refresh", context =>
            {
                var partitionKey = context.Connection.RemoteIpAddress?.ToString() ?? "anon";
                return RateLimitPartition.GetFixedWindowLimiter(
                    partitionKey,
                    _ => new FixedWindowRateLimiterOptions
                    {
                        PermitLimit = 60,
                        Window = TimeSpan.FromMinutes(1),
                        QueueProcessingOrder = QueueProcessingOrder.OldestFirst,
                        QueueLimit = 5
                    });
            });

            // FAQ publico — feedback POST. Limite mais apertado.
            options.AddPolicy("public-post", context =>
            {
                var partitionKey = context.Connection.RemoteIpAddress?.ToString() ?? "anon";
                return RateLimitPartition.GetFixedWindowLimiter(
                    partitionKey,
                    _ => new FixedWindowRateLimiterOptions
                    {
                        PermitLimit = 5,
                        Window = TimeSpan.FromMinutes(1),
                        QueueProcessingOrder = QueueProcessingOrder.OldestFirst,
                        QueueLimit = 0
                    });
            });

            // Leitura, autosave e SSE usam a credencial individual; clientes no mesmo IP não dividem a cota. #1725-1: só o
            // token no formato gerado particiona (pelo hash); o resto cai no IP. O teto por IP é do LimitePorIpPublico.
            options.AddPolicy(ComandaRateLimit.Leitura, context => RateLimitPartition.GetFixedWindowLimiter(
                ComandaRateLimit.Chave(context, context.Request.RouteValues["token"]?.ToString()),
                _ => new FixedWindowRateLimiterOptions { PermitLimit = 30, Window = TimeSpan.FromMinutes(1), QueueLimit = 0 }));
            options.AddPolicy(ComandaRateLimit.Rascunho, context => RateLimitPartition.GetFixedWindowLimiter(
                ComandaRateLimit.Chave(context, context.Request.RouteValues["token"]?.ToString()),
                _ => new FixedWindowRateLimiterOptions { PermitLimit = 120, Window = TimeSpan.FromMinutes(1), QueueLimit = 0 }));
            options.AddPolicy(ComandaRateLimit.Envio, context => RateLimitPartition.GetFixedWindowLimiter(
                ComandaRateLimit.Chave(context, context.Request.RouteValues["token"]?.ToString()),
                _ => new FixedWindowRateLimiterOptions { PermitLimit = 10, Window = TimeSpan.FromMinutes(1), QueueLimit = 0 }));
            options.AddPolicy(ComandaRateLimit.Stream, context => RateLimitPartition.GetConcurrencyLimiter(
                ComandaRateLimit.Chave(context, context.Request.RouteValues["token"]?.ToString()),
                _ => new ConcurrencyLimiterOptions { PermitLimit = 3, QueueLimit = 0 }));

            // Webhooks da Meta (WhatsApp, Instagram, Messenger). A Meta entrega em rajada a
            // partir de poucos IPs; 429 faz ela reenviar e, insistindo, desativar a assinatura.
            // O endpoint ja exige HMAC (X-Hub-Signature-256), entao aqui e so teto contra flood
            // nao autenticado. Particionado por IP, generoso (issue 1105).
            options.AddPolicy("webhook-meta", context =>
            {
                var partitionKey = context.Connection.RemoteIpAddress?.ToString() ?? "anon";
                return RateLimitPartition.GetFixedWindowLimiter(
                    partitionKey,
                    _ => new FixedWindowRateLimiterOptions
                    {
                        PermitLimit = 600,
                        Window = TimeSpan.FromMinutes(1),
                        QueueProcessingOrder = QueueProcessingOrder.OldestFirst,
                        QueueLimit = 0
                    });
            });

            // Rate limit pro signup de empresa nova. Particionado por IP pra
            // travar criacao em massa de tenants falsos. 5/IP/hora chega pra
            // demos pessoais e onboarding de cliente novo, com folga.
            options.AddPolicy("signup", context =>
            {
                var partitionKey = context.Connection.RemoteIpAddress?.ToString() ?? "anon";
                return RateLimitPartition.GetFixedWindowLimiter(
                    partitionKey,
                    _ => new FixedWindowRateLimiterOptions
                    {
                        PermitLimit = 5,
                        Window = TimeSpan.FromHours(1),
                        QueueProcessingOrder = QueueProcessingOrder.OldestFirst,
                        QueueLimit = 0
                    });
            });

            // Rate limit pra checagens de disponibilidade (email/CNPJ) feitas
            // inline durante signup. 30/IP/min cobre digitacao com debounce.
            options.AddPolicy("disponibilidade", context =>
            {
                var partitionKey = context.Connection.RemoteIpAddress?.ToString() ?? "anon";
                return RateLimitPartition.GetFixedWindowLimiter(
                    partitionKey,
                    _ => new FixedWindowRateLimiterOptions
                    {
                        PermitLimit = 30,
                        Window = TimeSpan.FromMinutes(1),
                        QueueProcessingOrder = QueueProcessingOrder.OldestFirst,
                        QueueLimit = 0
                    });
            });

            // #1784: frete público consulta ViaCEP, geocode e rota pagos a cada chamada e variar o número
            // fura o cache HTTP. 30/IP/min cobre o cliente digitando CEP e número no checkout.
            options.AddPolicy("frete-publico", context =>
                RateLimitPartition.GetFixedWindowLimiter(
                    context.Connection.RemoteIpAddress?.ToString() ?? "anon",
                    _ => new FixedWindowRateLimiterOptions
                    {
                        PermitLimit = 30,
                        Window = TimeSpan.FromMinutes(1),
                        QueueProcessingOrder = QueueProcessingOrder.OldestFirst,
                        QueueLimit = 0
                    }));

            // Chat do site (S36), público e anônimo. Abrir sessão: por IP, apertado (cada sessão é
            // uma linha no banco). Mandar mensagem: por sessão (hash do token), para um visitante não
            // gastar a cota do outro atrás do mesmo NAT; sem token, cai no IP. Ler: por IP, folgado
            // (o widget lê ao reconectar o stream).
            options.AddPolicy(ChatSiteRateLimit.AbrirSessao, context =>
                RateLimitPartition.GetFixedWindowLimiter(
                    context.Connection.RemoteIpAddress?.ToString() ?? "anon",
                    _ => new FixedWindowRateLimiterOptions { PermitLimit = 10, Window = TimeSpan.FromMinutes(1), QueueLimit = 0 }));
            options.AddPolicy(ChatSiteRateLimit.Mensagem, context =>
                RateLimitPartition.GetFixedWindowLimiter(
                    ChatSiteRateLimit.ChaveMensagem(context),
                    _ => new FixedWindowRateLimiterOptions { PermitLimit = ChatSiteRateLimit.MensagensPorMinuto, Window = TimeSpan.FromMinutes(1), QueueLimit = 0 }));
            // Identificação do visitante (#1430): por sessão, como a mensagem, e bem mais apertada.
            options.AddPolicy(ChatSiteRateLimit.Identificacao, context =>
                RateLimitPartition.GetFixedWindowLimiter(
                    ChatSiteRateLimit.ChaveMensagem(context),
                    _ => new FixedWindowRateLimiterOptions { PermitLimit = ChatSiteRateLimit.IdentificacoesPorMinuto, Window = TimeSpan.FromMinutes(1), QueueLimit = 0 }));
            options.AddPolicy(ChatSiteRateLimit.Stream, context =>
                RateLimitPartition.GetConcurrencyLimiter(
                    ChatSiteRateLimit.ChaveMensagem(context),
                    _ => new ConcurrencyLimiterOptions { PermitLimit = ChatSiteRateLimit.StreamsPorSessao, QueueLimit = 0 }));
            options.AddPolicy(ChatSiteRateLimit.Leitura, context =>
                RateLimitPartition.GetFixedWindowLimiter(
                    context.Connection.RemoteIpAddress?.ToString() ?? "anon",
                    _ => new FixedWindowRateLimiterOptions { PermitLimit = 60, Window = TimeSpan.FromMinutes(1), QueueLimit = 0 }));

            // Botão Testar das integrações (F16, #1246): 6 por minuto por loja e provider, para a
            // tela não virar martelo no provedor.
            options.AddPolicy(IntegracaoTesteRateLimit.Politica, context =>
                RateLimitPartition.GetFixedWindowLimiter(
                    IntegracaoTesteRateLimit.Chave(context),
                    _ => new FixedWindowRateLimiterOptions { PermitLimit = IntegracaoTesteRateLimit.PorMinuto, Window = TimeSpan.FromMinutes(1), QueueLimit = 0 }));

            // Busca de endereço (#4043): 60 por minuto por usuário.
            options.AddPolicy(SugestaoEnderecoRateLimit.Politica, context =>
                RateLimitPartition.GetFixedWindowLimiter(
                    SugestaoEnderecoRateLimit.Chave(context),
                    _ => new FixedWindowRateLimiterOptions { PermitLimit = SugestaoEnderecoRateLimit.PorMinuto, Window = TimeSpan.FromMinutes(1), QueueLimit = 0 }));

            // #1622-1, #1643-2, #1725-1, #1725-2: teto por IP encadeado ao da sessão ou do token nas rotas públicas.
            options.GlobalLimiter = LimitePorIpPublico.Criar();

            options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;            options.OnRejected = async (context, cancellationToken) =>
            {
                context.HttpContext.Response.StatusCode = StatusCodes.Status429TooManyRequests;

                if (context.Lease.TryGetMetadata(MetadataName.RetryAfter, out var retryAfter))
                {
                    context.HttpContext.Response.Headers["Retry-After"] = ((int)retryAfter.TotalSeconds).ToString();
                    context.HttpContext.Response.Headers["X-RateLimit-Reset"] = ((int)retryAfter.TotalSeconds).ToString();
                }
                else
                {
                    context.HttpContext.Response.Headers["Retry-After"] = "60";
                    context.HttpContext.Response.Headers["X-RateLimit-Reset"] = "60";
                }

                context.HttpContext.Response.ContentType = "application/json";
                var correlationId = context.HttpContext.Items["CorrelationId"] as string
                    ?? context.HttpContext.TraceIdentifier;
                var envelope = new ApiErrorResponse(
                    new ApiError(
                        "RATE_LIMIT_EXCEEDED",
                        "Muitas requisicoes",
                        "Limite de requisicoes atingido. Tente novamente mais tarde.",
                        correlationId));
                await context.HttpContext.Response.WriteAsJsonAsync(envelope, cancellationToken);
            };
        });

        return services;
    }

    // ── Observability (OpenTelemetry + Exception Handler) ────────────────────

    public static IServiceCollection AddEasyStockObservability(
        this IServiceCollection services,
        IConfiguration configuration,
        IWebHostEnvironment environment)
    {
        services.AddSingleton<MetricsService>();
        services.AddSingleton<IOperationalMetrics>(sp => sp.GetRequiredService<MetricsService>());
        services.AddProblemDetails();
        services.AddExceptionHandler<GlobalExceptionHandler>();
        services.AddEnderecoForaDoLogHttp();
        // #2376: espaço livre do disco no /health/disco, vigiado de fora (scripts/uptime/alvos.txt).
        services.AddHealthChecks().Add(new HealthCheckRegistration(
            "Disco", _ => DiscoHealthCheck.DoSistema(configuration), HealthStatus.Unhealthy, [DiscoHealthCheck.Tag]));

        // Opt-in, como no Web e no Worker (issue 1002): sem endpoint nao ha provider nem exporter.
        // Antes caia em localhost:4317 e mandava traces e metricas para o vazio em producao (#2107).
        // string.IsNullOrWhiteSpace: o compose injeta a env como string vazia.
        var otlpConfigured = configuration[ConfigurationKeys.OtlpEndpoint];
        if (string.IsNullOrWhiteSpace(otlpConfigured))
            return services;
        var otlpEndpoint = new Uri(otlpConfigured);

        // #2440: a exceção que o Npgsql grava no span sai redigida (o evento não passa pelo SpanQueRedige).
        ExcecaoDoSpanQueRedige.Instalar("Npgsql");

        services.AddOpenTelemetry()
            .ConfigureResource(resource => resource.AddService("EasyStock.Api"))
            .WithTracing(tracing =>
            {
                tracing
                    // I4.5 (#1698): o span do webhook leva o molde da rota, não o caminho do provedor.
                    .AddAspNetCoreInstrumentation(aspnet => aspnet.EnrichWithHttpResponse = (atividade, resposta) =>
                    {
                        if (CaminhoDoLog.TemSegredo(resposta.HttpContext))
                            atividade.SetTag("url.path", CaminhoDoLog.De(resposta.HttpContext));
                    })
                    // I8.2 (#1661): CEP e endereço do cliente não vão para o span dos provedores de mapa.
                    .AddHttpClientInstrumentation(http =>
                        http.EnrichWithHttpRequestMessage = EnderecoForaDaTelemetria.OcultarUrlNoSpan(configuration))
                    .AddNpgsql()
                    // #2376: o span sai com o mesmo mascaramento do log; antes do exporter.
                    .AddProcessor(new SpanQueRedige())
                    .AddOtlpExporter(options => options.Endpoint = otlpEndpoint);

                if (environment.IsDevelopment())
                {
                    tracing.AddConsoleExporter();
                }
                else
                {
                    // Em prod, amostra 10% das traces pra reduzir custo de egress
                    // OTLP e backend (Honeycomb/Tempo cobram por span). Health checks
                    // e polling endpoints ja sao filtrados pelo Serilog request logging.
                    // ParentBased: quando a Web/Admin ja decidiu amostrar o trace, a API
                    // segue a decisao — sem isso o ratio re-decide e quebra o trace
                    // distribuido Web -> Api -> Postgres no meio (issue 1002).
                    tracing.SetSampler(new ParentBasedSampler(new TraceIdRatioBasedSampler(0.1)));
                }
            })
            .WithMetrics(metrics =>
            {
                metrics
                    .AddMeter(MetricNames.MeterName)
                    .AddAspNetCoreInstrumentation()
                    .AddRuntimeInstrumentation()
                    .AddOtlpExporter(options => options.Endpoint = otlpEndpoint);

                if (environment.IsDevelopment())
                    metrics.AddConsoleExporter();
            });

        return services;
    }

    // ── Distributed Cache ────────────────────────────────────────────────────

    public static IServiceCollection AddEasyStockCache(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddMemoryCache();
        // #2002: quem grava o cardápio esvazia o menu público guardado nesta memória (MenuController).
        services.AddSingleton<EasyStock.Application.Ports.Output.ICardapioPublicoCache, EasyStock.Api.Services.Storefront.CardapioPublicoCache>();
        // #3576: miniatura da foto do cardápio, uma geração por chave.
        services.AddSingleton<EasyStock.Application.Ports.Output.IMiniaturaFotoCache, EasyStock.Api.Services.Storefront.MiniaturaFotoCache>();

        var redisConnectionString = configuration.GetConnectionString(ConfigurationKeys.ConnectionRedis);
        if (!string.IsNullOrWhiteSpace(redisConnectionString))
        {
            services.AddStackExchangeRedisCache(options =>
            {
                options.Configuration = redisConnectionString;
            });
        }
        else
        {
            services.AddDistributedMemoryCache();
        }

        return services;
    }

    // ── File Storage ─────────────────────────────────────────────────────────

    public static IServiceCollection AddEasyStockFileStorage(this IServiceCollection services, IConfiguration configuration)
    {
        // IFileStorage (provider switch Local/S3) vive em Infra.Async.Storage,
        // compartilhado com o Worker — que também precisa dele para o motor de relatórios.
        services.AddEasyStockFileStorageCore(configuration);

        services.AddSingleton<IImageProcessor, SkiaImageProcessor>();

        return services;
    }
}
