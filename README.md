# CoreBanking

Core bancário didático para portfólio, desenvolvido com .NET e utilizando exclusivamente dados e movimentações fictícios. O projeto simula operações financeiras e integrações externas para demonstrar conceitos de arquitetura, consistência e processamento assíncrono.

> **Aviso:** este projeto não é uma instituição financeira, não movimenta dinheiro real e não se conecta ao Banco Central do Brasil (BACEN), ao Pix ou a qualquer instituição financeira. A integração descrita como BACEN é um simulador local.

## Objetivos

- Implementar operações bancárias simuladas com regras explícitas e trilha de auditoria.
- Demonstrar um ledger de dupla entrada, idempotência e consistência transacional.
- Simular integrações externas resilientes e processamento assíncrono.
- Exercitar testes, observabilidade, documentação e execução local com ferramentas gratuitas e open source.

## Produtos e escopo

### Primeira fase

- Clientes fictícios e abertura de contas.
- Consulta de saldo e extrato.
- Depósitos e saques simulados.
- Transferências entre contas do sistema.
- Pix simulado, com chaves fictícias, limites e comprovantes.
- Cartão de débito virtual fictício, com reserva, liquidação integral e cancelamento.
- Agendamento e cancelamento de operações, quando permitido pelo estado.
- Comunicação simulada com serviços externos para consultas, comunicações, liquidação e reporte.

### Evoluções planejadas

- Cartão de crédito fictício e faturas.
- Empréstimos fictícios, parcelas e pagamentos.
- Poupança e simulação de rendimentos.
- Seguros simulados.

Os produtos são referências de domínio comuns no varejo bancário brasileiro; não representam ofertas, regras ou serviços de uma instituição específica.

## Arquitetura técnica

A primeira versão será um **monólito modular**, com API e workers que podem ser executados como processos separados. Essa abordagem mantém o desenvolvimento e a execução local simples, enquanto permite escalar os workers independentemente. A separação em microserviços só será considerada se houver uma necessidade concreta.

```text
Aplicações cliente
        |
        v
ASP.NET Core API
  |          \
  |           \-- Outbox transacional
  |                    |
  v                    v
PostgreSQL        Broker de mensagens
                       |
                       v
                Workers de integração
                       |
                       v
                Simulador BACEN
                       |
                       v
                 Inbox / estados
```

### Stack inicial

| Componente | Tecnologia planejada |
| --- | --- |
| Linguagem e runtime | C# / .NET 10 LTS |
| API HTTP | ASP.NET Core |
| Persistência relacional | PostgreSQL 18 |
| Acesso a dados | Entity Framework Core e provedor Npgsql compatível |
| Ambiente local | Docker Compose |
| Mensageria | RabbitMQ, executado localmente em container |
| Automação | GitHub Actions |

As versões de dependências são registradas nos arquivos do projeto e devem ser atualizadas conforme compatibilidade e suporte. Clientes, contas, depósitos, transferências internas e Pix fictícios têm implementação inicial.

### Módulos de domínio

- **Clientes:** cadastro de personagens fictícios e dados de demonstração.
- **Contas:** abertura, estado, titularidade e consulta.
- **Ledger:** lançamentos contábeis e projeções de saldo.
- **Pagamentos:** transferências internas e Pix simulado.
- **Integração:** adaptador do simulador externo, limites de taxa e processamento assíncrono.
- **Cartões e crédito:** funcionalidades planejadas para fases posteriores.
- **Auditoria:** histórico de transições e resultados relevantes.

Os módulos terão limites de responsabilidade explícitos. A implementação poderá organizá-los em projetos .NET separados dentro de uma única solução, sem introduzir chamadas de rede entre módulos locais.

## Fluxo de integração assíncrona

1. A API valida a requisição e sua chave de idempotência.
2. Em uma transação do PostgreSQL, registra a operação e o evento correspondente na **Outbox**.
3. Retorna um identificador de operação e o estado inicial, sem aguardar o simulador externo.
4. Um worker publica ou consome o evento e chama o adaptador do simulador, respeitando limites configurados.
5. A resposta é registrada de forma idempotente por meio de uma **Inbox**, e a operação avança para seu estado final ou para tratamento de falha.
6. O cliente consulta o estado pelo identificador da operação.

Estados de referência:

```text
Received -> Queued -> Processing -> Completed
                                \-> Failed
                                \-> RequiresReview
```

Uma operação que dependa de confirmação externa não será apresentada como concluída antes dessa confirmação. Tentativas repetidas deverão ser seguras: a entrega de mensagens poderá ocorrer mais de uma vez, e consumidores idempotentes evitarão efeitos duplicados. Falhas temporárias terão novas tentativas com atraso progressivo; mensagens que excederem a política serão encaminhadas para uma fila de falhas para inspeção e reprocessamento controlado.

## Regras financeiras e consistência

- Valores monetários serão representados em unidades menores inteiras (por exemplo, centavos para BRL), sem `float` ou `double`.
- Cada lançamento contábil terá ao menos duas partidas e deverá fechar em zero por moeda.
- Lançamentos confirmados serão imutáveis. Correções serão representadas por lançamentos compensatórios, não pela edição do histórico.
- Saldo será derivado do ledger ou mantido como projeção atualizável na mesma transação que registra os lançamentos.
- Operações concorrentes deverão preservar os invariantes financeiros no banco de dados.
- Chaves de idempotência terão escopo e política de retenção definidos; requisições repetidas não poderão executar a mesma operação financeira duas vezes.
- A trilha de auditoria registrará identificadores, estados e horários sem incluir segredos ou dados pessoais reais.

### Ledger e movimentações fictícias

O componente interno de ledger utiliza contas contábeis vinculadas a contas de clientes ou destinadas a contrapartidas do sistema. Cada partida usa centavos em BRL: valores positivos aumentam o saldo e negativos o diminuem. Uma conta de cliente não pode ficar negativa; uma conta de contrapartida pode.

O lançamento exige ao menos duas contas distintas, valores não nulos e soma zero. A migration adiciona proteções no PostgreSQL para rejeitar lançamentos incompletos ou desbalanceados, alterações de histórico e atualizações diretas de saldo. A confirmação atualiza as projeções de saldo na mesma transação, com bloqueio das contas em ordem determinística. Um estorno contém as partidas opostas ao lançamento original e não pode ser aplicado duas vezes ao mesmo lançamento.

Uma conta contábil de saldo zero é criada na mesma transação da conta de cliente; uma migration cria contas contábeis para contas já existentes. A API consulta a projeção e permite depósitos e transferências internos fictícios. Depósitos utilizam uma conta interna de contrapartida. Transferências com saldo insuficiente são registradas como rejeitadas, sem lançamentos.

Depósitos, transferências e Pix exigem o cabeçalho `Idempotency-Key` (até 128 caracteres, sem espaços nas extremidades). O escopo é o tipo de operação e a conta, ou, para transferências, o par **ordenado** de contas de origem e destino. Dentro do mesmo escopo, repetir dados idênticos retorna o mesmo resultado; repetir a chave com outros dados retorna `409`. A chave é mantida sem expiração. Uma transferência ou Pix rejeitado por saldo insuficiente mantém sua rejeição: uma nova tentativa exige outra chave. Contas inexistentes e entradas inválidas não reservam a chave.

Esse escopo substitui a unicidade global anterior: usar a mesma chave com outra conta ou outro par pode criar uma nova movimentação, inclusive ao alterar por engano origem ou destino em um retry. Clientes devem manter os dados da operação original em todas as tentativas e gerar chaves únicas. Operações anteriores continuam recuperáveis com sua conta ou par original. A reversão da migration de escopo falha sem apagar dados se existirem chaves iguais em escopos diferentes. Interrompa as versões antigas da API antes de aplicar a migration: elas não são compatíveis com os novos índices.

Uma transferência concluída grava o evento na Outbox junto com o lançamento e a operação. O worker publica eventos persistentes com confirmação no RabbitMQ; um consumidor registra a Inbox antes de confirmar a mensagem, deduplicando entregas. Falhas de processamento explicitamente sinalizadas recebem até três tentativas por sequência de entrega, com atrasos de 1 e 2 segundos em filas quorum; após a terceira falha, a mensagem vai para `corebanking.transfers.failed`. Mensagens inválidas também vão diretamente para essa fila. Em falhas de infraestrutura, o worker registra o erro e tenta reconectar com atraso progressivo, sem consumir o limite de falhas de processamento.

Como a entrega é pelo menos uma vez, uma interrupção entre a publicação e a confirmação pode gerar cópias e mais tentativas totais do que o limite por sequência. Erros inesperados interrompem o worker, em vez de serem tratados silenciosamente. O consumidor atual apenas registra a Inbox: futuros efeitos de negócio deverão ser gravados atomicamente com ela. Isso não representa comunicação ou liquidação com o BACEN.

## Escala e metas de carga

O cenário de referência para o **simulador de integração** é de até **10.000 requisições por minuto** (aproximadamente 167 por segundo em média). Isso é uma meta de projeto e de teste, não uma capacidade já medida ou garantida. **A medição ampliada dessa meta está adiada até o projeto estar mais maduro, conforme decisão do usuário.** Os cenários já existentes são limitados e não devem ser extrapolados para representar essa capacidade.

O sistema deverá observar, no mínimo:

- taxa de entrada e saída;
- tamanho e idade da mensagem mais antiga na fila;
- latência por operação e por integração;
- erros, tentativas, mensagens em fila de falhas e reprocessamentos;
- divergências entre ledger e projeções de saldo.

Aumentar o número de workers não deve permitir exceder o limite configurado para o serviço externo simulado. Nenhum número de instâncias ou meta de latência será tratado como garantia até que haja testes de carga reproduzíveis.

## Segurança e dados fictícios

- Utilizar apenas dados sintéticos gerados para desenvolvimento e demonstração.
- Não inserir credenciais, tokens, chaves ou connection strings com segredos no repositório.
- Configurações locais sensíveis devem ser fornecidas por variáveis de ambiente ou user secrets.
- Não usar CPFs, chaves Pix ou dados de cartões de pessoas reais. Dados de exemplo devem ser claramente identificados como fictícios e não devem ser usados para validar identidades reais.
- O simulador externo não fará chamadas de rede ao BACEN nem a participantes do Pix.

Os perfis HTTP e as portas do Compose usam loopback. Em `Development`, a configuração explícita `Authentication:Mode=Disabled` desativa a autenticação e rejeita conexões cujo endereço remoto não seja loopback; **não coloque um proxy na frente desse modo**, pois conexões encaminhadas podem parecer locais. Em outros ambientes, desativá-la é proibido e a API exige OIDC configurado. O simulador não tem autenticação. Mesmo com OIDC e vínculos, não há isolamento de tenants, TLS obrigatório na API ou garantias para produção: não exponha os serviços nem use dados reais. `/health` e `/health/ready` são anônimos; o último expõe o estado das dependências. O rate limit é local a cada instância.

Os valores padrão do Compose e exemplos no README são exclusivamente locais; alterá-los não torna o projeto adequado à produção. Arquivos `.env` e `.env.*` são ignorados pelo Git, exceto `.env.example`, que deve conter somente exemplos sem segredos. Revise logs e configurações antes de compartilhá-los, e não habilite o registro de dados sensíveis do EF Core. Não há política automatizada de retenção ou exclusão de dados fictícios; use uma base isolada para cada demonstração ou teste.

### Identidade e perfis operacionais

A API aceita access tokens JWT assinados com RS256 por um provedor OIDC, validando assinatura, emissor, audiência e validade. Requer a claim `typ` igual a `Bearer` e roles na claim multivalorada `roles`. Os perfis são independentes: atribua todos os necessários a cada identidade.

| Perfil | Permissões |
| --- | --- |
| `operador` | Cadastro de clientes, contas e chaves Pix; consultas de operações e reservas da própria conta autorizada |
| `financeiro` | Criação de depósitos, transferências e operações Pix; emissão e movimentação de cartões de débito fictícios |
| `administrador` | Reprocessamento de operações Pix e gestão de vínculos de clientes e contas |

Sem token válido, as rotas protegidas respondem `401`; sem o perfil exigido, `403`. Além do perfil, as rotas de clientes e contas exigem os vínculos descritos abaixo. Os perfis e vínculos não substituem gestão de credenciais ou proteção contra abuso.

Para experimentar com Keycloak local e gratuito, crie um arquivo `.env.identity` ignorado pelo Git, com credenciais locais não vazias e distintas:

```text
KEYCLOAK_ADMIN_USER=<usuario-admin-local>
KEYCLOAK_ADMIN_PASSWORD=<senha-admin-local>
KEYCLOAK_DB_PASSWORD=<senha-banco-keycloak>
```

Proteja o arquivo e não compartilhe credenciais. O acesso ao Docker também permite lê-las. Execute o perfil opcional:

```powershell
docker compose --env-file .\.env.identity --profile identity up -d keycloak
```

O Keycloak utiliza um PostgreSQL próprio, sem porta publicada, com volume persistente separado do banco bancário. Recriar os containers preserva o realm e os usuários; remover o volume apaga esses dados. Não use `docker compose down --volumes` no projeto compartilhado. O usuário administrativo inicial é criado apenas na primeira inicialização; alterar as variáveis depois não muda sua senha. Da mesma forma, alterar `KEYCLOAK_DB_PASSWORD` não altera a senha do PostgreSQL já inicializado. Preserve as credenciais e faça backup antes de intervenções. Configurações de um Keycloak anterior com armazenamento efêmero não são migradas automaticamente.

No console `http://localhost:8080`, crie um realm `corebanking`, os três realm roles acima e um client para obter access tokens. Configure mappers no client scope para incluir no **access token**: a audiência `corebanking-api` e os realm roles na claim multivalorada `roles` (não no ID token). Atribua ao usuário ou service account os roles apropriados e confirme as claims emitidas. Use Authorization Code com PKCE para clientes interativos; não salve segredos ou tokens no repositório.

Na instalação local preparada para esta demonstração, o realm já possui `operador-ficticio`, `administrador-ficticio` e o client público `corebanking-local`, com PKCE S256 e redirecionamento `http://127.0.0.1:8400/callback`. As senhas locais estão no arquivo `.env.identity`; o usuário administrativo do console é definido por `KEYCLOAK_ADMIN_USER`, enquanto `KEYCLOAK_OPERATOR_PASSWORD` e `KEYCLOAK_APP_ADMIN_PASSWORD` correspondem aos usuários fictícios. O redirecionamento pressupõe um cliente de autenticação ouvindo nessa porta, que não é fornecido pela aplicação. Em outra instalação, configure esses recursos no console antes de usá-los.

No terminal da API, além das conexões já documentadas, selecione OIDC explicitamente:

```powershell
$env:Authentication__Mode = 'Oidc'
$env:Authentication__Authority = 'http://localhost:8080/realms/corebanking'
$env:Authentication__Audience = 'corebanking-api'
dotnet run --project .\src\CoreBanking.Api
```

Envie `Authorization: Bearer <access-token>` nas rotas protegidas. HTTP para discovery só é aceito em `Development` e para loopback; nos demais ambientes a autoridade deve ser HTTPS. O Keycloak `start-dev`, este banco local e o modo sem autenticação servem apenas para testes locais. Reiniciar a API com outro modo requer alterar as variáveis e reiniciar o processo.

### Acesso a clientes e contas

Em OIDC, os vínculos identificam uma conta ou um cliente pelo par exato `iss` e `sub` do access token validado. Criar um cliente registra seu vínculo com o criador e a auditoria na mesma transação. Consultar o cliente ou abrir conta exige seu vínculo; cliente inexistente ou sem vínculo retorna `404`. A abertura cria o vínculo de conta para o operador na mesma transação da conta e do ledger. Os vínculos são independentes: acesso ao cliente não concede acesso às contas existentes, nem acesso à conta concede consulta ao cadastro do cliente. Respostas de conta ainda incluem o identificador do cliente.

Clientes e contas preexistentes não recebem vínculos automáticos. A migration `20261201095000_AddCustomerAccess` deve ser aplicada antes de executar esta versão; foi aplicada ao banco local compartilhado em 01/12/2026 após backup restaurado e migration testada em cópia isolada. Em OIDC, clientes históricos sem vínculo ficam inacessíveis para consulta e abertura de conta até concessão administrativa explícita. Os vínculos de conta existentes não são alterados. Antes de migrar outras bases, faça backup e teste sua restauração, revise e aprove os vínculos históricos e coordene a substituição de todas as instâncias antigas, que ainda expõem clientes globalmente. Não infira identidades automaticamente. O plano e os riscos de reversão estão em [DEVELOPMENT_FLOW.md](./DEVELOPMENT_FLOW.md#isolamento-oidc-de-clientes).

Na base local compartilhada, os quatro clientes e as quatro contas históricas foram vinculados ao `operador-ficticio` do Keycloak local, após aprovação, backup e testes em cópia restaurada. As concessões de cliente e de conta foram auditadas separadamente. A API não foi colocada automaticamente em modo OIDC; a troca de modo continua exigindo corte coordenado. Preserve e restaure o banco do Keycloak junto com o bancário: recriar o realm ou o usuário pode mudar o emissor ou o `sub` e invalidar os vínculos existentes.

Um administrador pode conceder ou revogar um vínculo, inclusive o próprio, sem vínculo prévio com o recurso:

```text
POST /api/v1/accounts/{accountId}/access/grant
POST /api/v1/accounts/{accountId}/access/revoke
POST /api/v1/customers/{customerId}/access/grant
POST /api/v1/customers/{customerId}/access/revoke
Content-Type: application/json

{"issuer":"https://issuer.example/realms/corebanking","subject":"operador-ficticio"}
```

Use o emissor e subject exatos emitidos pelo provedor configurado. Concessões e revogações repetidas respondem `204` sem criar novo evento; recurso inexistente responde `404`. Alterações efetivas são auditadas com executor e alvo na mesma transação; falha de auditoria reverte a alteração. `AccountAccessAudit` e `CustomerAccessAudit` não permitem alteração ou exclusão comuns; como a auditoria operacional, exigem retenção e proteção administrativas e não impedem adulteração por administrador do banco.

Consultas de conta, extrato, depósitos, Pix, cartões e reservas pendentes, criações de depósito, chave ou operação Pix, reprocessamentos Pix e operações de cartão exigem vínculo com a conta. Transferências, inclusive consultas e replays, exigem vínculo com origem **e** destino. Sem vínculo, a API responde `404`. Perfis continuam independentes, de modo que administrar vínculos não concede outros perfis.

Uma requisição autorizada mantém um bloqueio compartilhado no vínculo de cliente ou conta até o fim da requisição; a revogação aguarda requisições que já adquiriram esse bloqueio. Quando ela é confirmada, novas verificações não aceitam o vínculo removido. Processamento assíncrono já aceito continua independentemente de revogação. A verificação usa uma segunda conexão PostgreSQL, em pool separado por tipo de vínculo, durante a requisição; dimensione conexões e monitore contenção e timeouts. O bloqueio protege os endpoints da API, não acessos diretos ao banco ou chamadas internas aos serviços.

No modo local `Disabled`, não há verificação ou criação automática de vínculos de clientes ou contas e a gestão de vínculos não está disponível.

### Auditoria operacional

Depósitos concluídos, transferências concluídas ou rejeitadas por saldo insuficiente, criação de Pix aceita ou rejeitada por saldo, reprocessamentos Pix aceitos e emissão, autorização, liquidação e cancelamento de cartões de débito fictícios geram eventos na tabela `OperationAuditEvents`. O evento é gravado na **mesma transação** da alteração: se a auditoria falhar, a operação é revertida. Não são criados eventos para repetições idempotentes, conflitos, validações inválidas, autenticação/autorização negada ou reprocessamentos recusados; também não são registrados os processamentos automáticos do worker. Operações anteriores à migration não recebem auditoria retroativa.

Cada evento contém ação, resultado, ID da operação, data, ID da requisição e executor. Com OIDC são armazenados o emissor e o `sub` do token validado; operações sem um único `sub` e `iss` válidos são recusadas com `403`. No modo local sem autenticação, o executor é `LocalAnonymous`, sem identificação individual. Não são armazenados tokens, chave de idempotência, valores ou corpos de requisições. O `sub` pode identificar uma pessoa dependendo do provedor: use identidades fictícias e trate a tabela como dado restrito.

Uma consulta administrativa no PostgreSQL pode filtrar uma operação fictícia, mantendo o resultado limitado:

```sql
SELECT "OccurredAt", "Action", "Outcome", "ActorKind", "Issuer", "Subject", "RequestId"
FROM "OperationAuditEvents"
WHERE "OperationId" = '<id-da-operacao>'::uuid
ORDER BY "OccurredAt", "Id"
LIMIT 100;
```

Não há endpoint de consulta de auditoria ou retenção automática. A tabela cresce no banco e requer política de retenção e manutenção privilegiada; não há buffer de histórico na aplicação. Triggers impedem `UPDATE`, `DELETE` e `TRUNCATE` comuns, e a reversão da migration é bloqueada se houver eventos. Isso não impede adulteração por um administrador do banco nem substitui controles de acesso, armazenamento imutável externo ou auditoria completa de segurança. A migration precisa ser aplicada antes de executar esta versão.

## Requisitos para desenvolvimento local

Após a implementação da estrutura inicial, o ambiente de desenvolvimento deverá ter:

- Windows, macOS ou Linux;
- .NET 10 SDK;
- Docker Engine/Desktop com Docker Compose;
- Git.

Verifique as ferramentas instaladas:

```powershell
dotnet --version
docker --version
docker compose version
git --version
```

### Executar localmente

O RabbitMQ usa um hostname estável (`rabbitmq` em instalações novas), pois o nome do nó determina quais dados são lidos do volume. **Antes de atualizar um ambiente com volume RabbitMQ existente**, obtenha o hostname do container anterior com `docker inspect --format '{{.Config.Hostname}}' corebanking-rabbitmq-1` e registre `RABBITMQ_HOSTNAME=<hostname-anterior>` em `.env`. Se usar `--env-file`, inclua o mesmo valor no arquivo indicado. Não recrie o broker sem confirmar o nome anterior; se o container antigo não estiver disponível, inspecione o volume e faça backup antes de prosseguir. Um nome diferente pode fazer filas existentes parecerem ausentes; não remova o volume nem declare novas filas como solução.

Com o Docker Engine ativo, execute na raiz do repositório. Os comandos abaixo usam PowerShell:

```powershell
docker compose up -d
dotnet tool restore
dotnet restore
dotnet build

# Credenciais exclusivamente locais do Compose; substitua se configurou outras.
$env:ConnectionStrings__Banking = "Host=localhost;Port=5432;Database=corebanking;Username=corebanking;Password=corebanking_local"
dotnet ef database update --project .\src\CoreBanking.Infrastructure --startup-project .\src\CoreBanking.Infrastructure
# Necessários para o health check de prontidão da API.
$env:RabbitMQ__ConnectionString = "amqp://corebanking:corebanking_local@localhost:5672/"
$env:Pix__SimulatorUrl = "http://localhost:5272"
dotnet run --project .\src\CoreBanking.Api
```

O Compose publica as portas apenas em `localhost`. Para uso local, o PostgreSQL e o RabbitMQ usam por padrão o usuário `corebanking` e a senha `corebanking_local`; são credenciais exclusivas de desenvolvimento e não devem ser reutilizadas em outros ambientes. O painel local do RabbitMQ fica em `http://localhost:15672`. O healthcheck do RabbitMQ permite até 20 segundos para o comando de diagnóstico, que pode demorar em máquinas sob pressão de recursos; isso não substitui a verificação de alarmes, filas e consumidores.

Execute `dotnet test` em outro terminal: os testes de integração exigem Docker ativo e criam um PostgreSQL isolado e temporário. As migrations não são aplicadas automaticamente ao iniciar a API; execute o comando acima após atualizá-las. Para utilizar a API em um novo terminal, defina novamente `ConnectionStrings__Banking` antes de executar `dotnet run`.

O GitHub Actions executa restore, build, testes e validação das regras Prometheus em pushes e pull requests, usando um runner Linux com Docker. O workflow usa `actions/checkout@v7` e `actions/setup-dotnet@v6`, que já executam sobre Node.js 24 e eliminam o aviso de depreciação do Node.js 20. Isso permite validar o código no CI sem alterar a política de segurança do Windows, mas não garante que os executáveis serão aceitos localmente.

### Imagens no GitHub Container Registry

Depois que o CI passa em um push para `main`, o GitHub Actions constrói e publica três imagens no GHCR: `ghcr.io/honangurgel/corebanking-api`, `ghcr.io/honangurgel/corebanking-worker` e `ghcr.io/honangurgel/corebanking-simulator`. Cada uma recebe a tag `sha-<commit-completo>`; branches e pull requests apenas constroem as imagens, sem publicá-las. A publicação das três imagens é independente: se alguma falhar, corrija e execute o workflow novamente antes de considerar o conjunto completo. Não há tag `latest`, promoção automática ou deploy em um servidor.

Os pacotes nascem privados mesmo para repositórios públicos e estão sujeitos às cotas do GitHub. Após a primeira publicação, o proprietário pode tornar cada pacote público em **Package settings > Change visibility**; essa mudança é irreversível. Imagens públicas no GHCR não consomem a cota de armazenamento e transferência do GitHub Packages. Consulte os [preços e limites do GitHub Packages](https://docs.github.com/en/billing/managing-billing-for-your-products/managing-billing-for-github-packages/about-billing-for-github-packages) antes de utilizar pacotes privados. O workflow usa somente o `GITHUB_TOKEN` do próprio repositório, com permissão de escrita em pacotes no job de publicação.

As imagens não criam nem migram o banco e não incluem RabbitMQ, PostgreSQL, OIDC ou Jaeger. Configuração e segredos devem ser fornecidos pelo ambiente de execução, nunca embutidos nas imagens. Não exponha os serviços publicamente: o simulador não tem autenticação e os modos locais dependem de loopback. Em containers separados, `localhost` se refere ao próprio container; o worker só aceita URL loopback para o simulador, e o exportador OTLP também só aceita loopback. Apenas dados fictícios devem ser usados.

#### Demonstração isolada das imagens

O arquivo `compose.local.yaml` cria banco e broker próprios, com volumes distintos do Compose principal. API, worker e simulador compartilham o namespace de rede do simulador; a API e o simulador escutam somente em loopback **dentro** desse namespace, sem portas HTTP publicadas no host. O PostgreSQL é publicado em uma porta local aleatória apenas para executar migrations. Esse modo sem autenticação é exclusivamente para demonstração com dados fictícios; administradores Docker e outros processos com acesso ao namespace podem acessar os serviços. Não é implantação pública nem configuração de produção.

Em um terminal PowerShell dedicado, confira que o histórico das migrations corresponde às imagens. Este exemplo foi validado com as imagens públicas do merge `60e50f9fabe206320f4d777465e2671ca8fadf63` e limita a migration ao esquema de cartão `20261127141339_AddDebitCard`. Migrations mais recentes precisam ser aplicadas somente após atualizar a tag das imagens e confirmar compatibilidade. Gere a senha apenas ao criar volumes novos; ao reutilizá-los, defina a mesma senha alfanumérica usada inicialmente, em vez de gerar outra:

```powershell
$env:COREBANKING_IMAGE_SHA = '60e50f9fabe206320f4d777465e2671ca8fadf63'
# Somente para volumes novos; preserve a senha fora do repositório.
$env:COREBANKING_DEMO_PASSWORD = [guid]::NewGuid().ToString('N')
docker compose -p corebanking-demo -f .\compose.local.yaml up -d --wait postgres rabbitmq simulator
if ($LASTEXITCODE -ne 0) { throw 'Falha ao iniciar as dependências.' }
$repository = (Get-Location).Path
$migrationCommand = @'
set -eu
mkdir -p /tmp/corebanking-source
tar -C /source --exclude=bin --exclude=obj -cf - src .config CoreBanking.sln global.json | tar -C /tmp/corebanking-source -xf -
cd /tmp/corebanking-source
dotnet tool restore
dotnet restore src/CoreBanking.Infrastructure/CoreBanking.Infrastructure.csproj
dotnet ef database update 20261127141339_AddDebitCard --project src/CoreBanking.Infrastructure --startup-project src/CoreBanking.Infrastructure
'@
docker run --rm --network corebanking-demo_default --mount "type=bind,source=$repository,target=/source,readonly" --env "ConnectionStrings__Banking=Host=postgres;Database=corebanking_demo;Username=corebanking_demo;Password=$env:COREBANKING_DEMO_PASSWORD" mcr.microsoft.com/dotnet/sdk:10.0 sh -c $migrationCommand
if ($LASTEXITCODE -ne 0) { throw 'Falha ao aplicar migrations no banco da demonstração.' }
docker compose -p corebanking-demo -f .\compose.local.yaml up -d api worker
if ($LASTEXITCODE -ne 0) { throw 'Falha ao iniciar API e worker.' }
docker compose -p corebanking-demo -f .\compose.local.yaml ps
```

Após a inicialização, consulte a prontidão por um container temporário no mesmo namespace, sem publicar a API:

```powershell
$simulator = docker compose -p corebanking-demo -f .\compose.local.yaml ps -q simulator
docker run --rm --network "container:$simulator" curlimages/curl:8.17.0 --fail --silent --show-error http://127.0.0.1:8080/health/ready
```

Comandos de API adicionais também devem ser executados nesse namespace. `docker compose -p corebanking-demo -f .\compose.local.yaml down` para os serviços e mantém os volumes; preserve a senha fora do repositório se for reutilizar esses volumes, pois alterar a variável não altera usuários já criados. Para remover os dados fictícios, confira o projeto e os volumes antes de executar `down --volumes`; isso é destrutivo. Se o simulador for recriado, recrie também API e worker para compartilharem o novo namespace. Tracing e o Prometheus local não estão conectados a essa topologia; as imagens publicadas refletem o commit da tag, não alterações locais posteriores.

Para executar o worker em outro terminal, após aplicar as migrations:

```powershell
$env:ConnectionStrings__Banking = "Host=localhost;Port=5432;Database=corebanking;Username=corebanking;Password=corebanking_local"
$env:RabbitMQ__ConnectionString = "amqp://corebanking:corebanking_local@localhost:5672/"
dotnet run --project .\src\CoreBanking.Worker
```

Para inspecionar falhas, use o painel local do RabbitMQ e consulte logs e conteúdo antes de agir. Após corrigir a causa, execute o comando abaixo em outro terminal com `RabbitMQ__ConnectionString` configurada. Ele reenvia **uma mensagem do início** da fila de falhas e reinicia seu contador; não seleciona um ID específico nem altera o conteúdo. Mensagens inválidas retornarão à fila até serem corrigidas por procedimento apropriado. Repita apenas após verificar o resultado.

```powershell
dotnet run --project .\src\CoreBanking.Worker -- --reprocess-failed
```

Uma interrupção durante o reenvio pode produzir duplicatas; a Inbox evita registros duplicados. Não altere manualmente o ledger para reprocessar eventos.

### Simulador de liquidação

O projeto `CoreBanking.Simulator` fornece um contrato **fictício e independente** para desenvolver a integração. Execute-o localmente:

```powershell
dotnet run --project .\src\CoreBanking.Simulator --launch-profile http
```

Em `http://localhost:5272`, `GET /api/v1/institutions` apresenta um pequeno catálogo estático de nomes e ISPBs públicos. Os dados são referências, não representam conexão com as instituições e não são uma lista atualizada automaticamente. Fonte: [participantes do SPI — Banco Central](https://www.bcb.gov.br/content/estabilidadefinanceira/spi-pdf/participantes-spi-20261120.pdf).

`POST /api/v1/settlements` recebe `operationId` e `keyId` como UUIDs fictícios, `institutionIspb`, `direction` (`Outgoing` ou `Incoming`), `amountMinor`, `scenario` (`Confirm`, `Reject` ou `Unavailable`) e `delayMilliseconds` (0 a 10000). Para a mesma requisição, devolve a mesma decisão fictícia; `Unavailable` retorna HTTP 503. O serviço não guarda solicitações, não registra liquidações, não valida propriedade de chaves e não movimenta saldos reais. O worker consome suas respostas somente no fluxo fictício.

### Pix fictício

O fluxo inicial implementa envio e recebimento **exclusivamente simulados**. O limite é R$ 999.999.999.999.999,99 por operação (99.999.999.999.999.999 centavos). Uma chave local fictícia é um UUID criado por `POST /api/v1/pix/keys`, com `{"accountId":"..."}`. Para recebimento é necessário informar uma chave criada para a conta; no envio, o UUID representa uma chave externa fictícia e não é consultado em nenhum diretório real.

`POST /api/v1/pix/operations` exige `Idempotency-Key` e recebe `accountId`, `keyId`, `institutionIspb`, `direction` (`Outgoing` ou `Incoming`), `amountMinor` e `scenario` (`Confirm` ou `Reject`). Retorna `202` para operação aceita e o estado atual também nos replays; requisições com a mesma chave e conta, mas outros dados, retornam `409`. Saldo insuficiente é persistido e exige nova chave para tentar novamente. `GET /api/v1/pix/operations/{id}` consulta o estado; `GET /api/v1/pix/operations/{id}/receipt` traz os lançamentos e a trilha de estados, inclusive para operações não confirmadas.

No envio, o lançamento de reserva reduz o saldo disponível da conta imediatamente e credita uma conta contábil interna; confirmação transfere a reserva para compensação fictícia, enquanto rejeição devolve o valor à conta. No recebimento, o crédito só ocorre após confirmação. Cada mudança de estado e lançamento é persistida atomicamente. O próprio registro `Pending` funciona como fila durável no PostgreSQL, independente da Outbox de transferências internas; workers usam bloqueios `SKIP LOCKED` para evitar processamento simultâneo. A chamada ao simulador é determinística para a mesma operação e pode ser repetida após interrupção.

Configure o endereço **local** antes de iniciar o worker:

```powershell
$env:Pix__SimulatorUrl = "http://localhost:5272"
```

O worker aceita somente origem HTTP loopback e não segue redirecionamentos. Sem configuração, o processamento Pix fica desativado e as operações permanecem pendentes. Falhas temporárias do simulador são tentadas três vezes, com atrasos de 1 e 2 segundos. Após três falhas, ou resposta inválida, a operação passa a `RequiresReview` e a reserva permanece intacta. Depois de investigar e corrigir a causa, `POST /api/v1/pix/operations/{id}/retry` reinicia as tentativas mantendo os dados e o cenário originais; nunca libere a reserva manualmente por suposição. Uma indisponibilidade do PostgreSQL é tentada novamente pelo worker. As filas e as políticas Pix não usam a fila RabbitMQ de falhas de transferências.

As chamadas Pix ao simulador são limitadas globalmente por banco: 600 permissões por janela móvel de 60 segundos e 10 chamadas simultâneas por padrão. O limite é compartilhado por workers conectados ao mesmo PostgreSQL; operações que aguardam capacidade permanecem pendentes sem consumir tentativas. São permitidos picos até o limite, não há distribuição uniforme da taxa. A permissão é registrada antes da chamada e permanece contabilizada após falhas ou interrupções, mesmo se a chamada não ocorrer.

Os limites são valores de desenvolvimento, não uma capacidade medida. Para alterá-los, pare todos os workers, atualize a única linha de `"PixThrottleSettings"` no PostgreSQL (`"RequestsPerMinute"` de 1 a 100000; `"MaxConcurrent"` de 1 a 100) e reinicie todos com esta versão. Não execute versões antigas dos workers simultaneamente, pois elas não respeitam o limite. Os bloqueios de concorrência dependem da conexão PostgreSQL; interrupções abruptas e atrasos entre a concessão e a chamada não constituem uma garantia rígida de taxa ou concorrência no simulador. O acesso direto ao simulador não passa por este controle.

O simulador não persiste suas respostas nem representa BACEN, DICT ou liquidação real. Nesta demonstração a decisão é escolhida na requisição, sem autenticação, apenas para testes locais; não use o sistema para movimentação real.

`GET /health` verifica apenas se a API está em execução. `GET /health/ready` verifica conexão e consulta ao PostgreSQL, conexão autenticada ao RabbitMQ e resposta de saúde do simulador local. Configure as três variáveis no processo da API e inicie o simulador; a ausência ou indisponibilidade de qualquer dependência resulta em HTTP 503 e estado `Unhealthy`, incluindo quando o Pix está desativado no worker. O resultado contém apenas o estado geral e os estados `postgres`, `rabbitmq` e `simulator`, sem detalhes de conexão. A verificação não confirma migrations, filas, funcionamento dos workers ou capacidade de processamento. Cada consulta abre uma conexão ao broker: use frequência moderada e não exponha a API publicamente.

A API limita requisições por IP em janela fixa de um minuto, por instância, com padrão de 600 e resposta HTTP 429 sem fila. O valor pode ser alterado por `RateLimiting__PermitsPerMinute`; as rotas sob `/health` são isentas. Sem configuração confiável de proxy, o endereço observado pode ser compartilhado por vários clientes; não é um limite distribuído nem uma proteção de segurança.

### Logs e correlação de operações

API, worker e simulador emitem logs de console em JSON estruturado. Para acompanhar um Pix, busque `OperationId` (o `id` retornado pela API) nos logs da API, do worker e do simulador. Para transferências, busque `TransferId`; o worker também registra `MessageId` na publicação e no consumo, inclusive em falhas e reentregas. A API registra `RequestId` junto ao identificador retornado para vincular cada requisição à operação; replays idempotentes mantêm o mesmo identificador de operação. Reprocessamentos Pix registram se foram aceitos. Logs após processamento indicam o estado persistido, não garantem que uma linha foi emitida antes de uma interrupção.

Essa correlação por identificador de negócio é independente do tracing opcional abaixo. Não são registrados corpos, chaves de idempotência ou valores nos eventos adicionados; configure e proteja também os logs do framework e da infraestrutura. O projeto não armazena logs em banco nem em buffers próprios: configure coleta e retenção externamente. As mensagens registram apenas campos pequenos e não serializam payloads inteiros; os resultados limitados de memória e vazão estão nos cenários de carga abaixo.

### Tracing distribuído local

O tracing OpenTelemetry é desativado por padrão. Para visualização gratuita e local, após aplicar as migrations, inicie somente o serviço opcional e configure **cada terminal** antes de iniciar API, worker e simulador:

```powershell
docker compose --profile tracing up -d jaeger
$env:Tracing__Enabled = "true"
$env:Tracing__OtlpEndpoint = "http://127.0.0.1:4317"
```

Inicie os três processos conforme as seções anteriores e abra `http://127.0.0.1:16686`. Os serviços no Jaeger são `corebanking-api`, `corebanking-worker` e `corebanking-simulator`. Para desativar, remova ou defina `Tracing__Enabled` como `false` e reinicie cada processo. O endpoint OTLP aceita somente origem HTTP com IP literal loopback, sem caminho ou credenciais; o exportador não usa proxy nem segue redirects. O Jaeger armazena os traces em memória, sem autenticação e sem persistência: não exponha suas portas e espere perda do histórico ao reiniciar. Encerre-o com `docker compose --profile tracing stop jaeger` quando terminar.

A API persiste o `traceparent` W3C gravado na operação Pix ou na Outbox; o worker o restaura e propaga nas mensagens e na chamada HTTP ao simulador. Retries RabbitMQ geram novos spans e preservam o contexto; no retry manual Pix, uma nova requisição rastreada substitui o contexto anterior. Registros antigos ou contextos inválidos podem iniciar outro trace. Não são persistidos `tracestate` nem `baggage`. O runtime pode propagar ou registrar um contexto recebido mesmo sem o exportador habilitado, dependendo de listeners ativos. Uma reversão da migration remove as colunas de contexto de tracing; ela não remove as operações.

Os instrumentos HTTP podem incluir caminhos, nomes de parâmetros, endereços e metadados. Não envie dados reais, credenciais ou segredos em URLs; a redação padrão de valores de query não protege nomes de parâmetros ou caminhos. Não configure captura de cabeçalhos ou corpos sensíveis. Proteja também as mensagens e o banco, que agora contêm identificadores de trace.

Cada processo usa fila de exportação de até 256 spans e lotes de até 64; spans podem ser descartados por fila cheia, interrupção ou falha do coletor, sem afetar a transação. Ausência de trace não comprova ausência de operação: confira o processo, a conectividade, os logs do Jaeger e os diagnósticos internos do OpenTelemetry. O SDK pode não registrar falhas do exportador nos logs normais da aplicação. O serializador OTLP desta versão solicita um buffer de 750.000 bytes, arredondado pelo pool para aproximadamente 1 MiB no LOH por exportador ativo; isso não foi medido neste cenário e não representa limite total de memória. Meça antes de usar sob carga.

### Métricas operacionais

O worker publica instrumentos .NET `System.Diagnostics.Metrics` no meter `CoreBanking.Worker`. Um coletor externo compatível é necessário; nenhum endpoint ou armazenamento de métricas é iniciado automaticamente. Com `dotnet-counters` instalado, por exemplo, use `dotnet-counters monitor --process-id <PID-do-worker> --counters CoreBanking.Worker`. Para HTTP, o ASP.NET Core disponibiliza suas métricas nativas, incluindo `http.server.request.duration` no meter `Microsoft.AspNetCore.Hosting`.

| Instrumento | Significado |
| --- | --- |
| `corebanking.pix.processed` | Contagem de processamentos persistidos, por `status`; `Pending` indica nova tentativa agendada. |
| `corebanking.pix.throttled` | Seleções adiadas por limite de taxa ou concorrência, não operações únicas. |
| `corebanking.pix.simulator.duration` | Duração de cada chamada ao simulador, em segundos, inclusive falhas e cancelamentos. |
| `corebanking.transfer.messages` | Eventos por `outcome`: `published`, `acknowledged`, `retry`, `failed` ou `invalid`. |
| `corebanking.backlog.count` | Quantidade de Pix pendentes ou mensagens Outbox não publicadas, por `queue`. |
| `corebanking.backlog.oldest.age` | Idade em segundos do registro mais antigo dessas filas, ou zero se vazias. |
| `corebanking.debit.authorization.open.count` | Quantidade global de autorizações de débito `Authorized`. |
| `corebanking.debit.authorization.open.oldest.age` | Idade em segundos da reserva aberta mais antiga, ou zero quando não há reservas abertas. |
| `corebanking.debit.authorization.open.sampled` | Instante da última coleta bem-sucedida, em segundos Unix no relógio do PostgreSQL. |
| `corebanking.rabbitmq.queue.ready` | Mensagens prontas em cada fila de transferências, sem incluir entregas ainda não confirmadas. |
| `corebanking.rabbitmq.delivery.age` | Histograma em segundos entre a publicação de cada cópia pela Outbox e cada entrega observada pelo worker. |
| `corebanking.rabbitmq.delivery.age.unavailable` | Entregas sem timestamp válido para calcular o tempo, inclusive mensagens antigas. |
| `corebanking.ledger.reconciliation.accounts` | Contas contábeis verificadas no último ciclo completo. |
| `corebanking.ledger.reconciliation.mismatches` | Contas cujo saldo projetado divergiu da soma das partidas confirmadas no último ciclo completo. |
| `corebanking.ledger.reconciliation.started` | Início do último ciclo completo, em segundos Unix no relógio do worker. |
| `corebanking.ledger.reconciliation.completed` | Conclusão do último ciclo completo, em segundos Unix no relógio do worker. |

As contagens são eventos por processo, não totais financeiros: reinícios, replays e falhas entre transação e emissão podem gerar perda ou duplicidade. Os indicadores de backlog consultam o PostgreSQL a cada 30 segundos somente enquanto houver um coletor inscrito; as filas RabbitMQ são consultadas no mesmo intervalo enquanto o worker estiver conectado e houver coletor. Erros são registrados e não produzem uma amostra de sucesso. As amostras são globais ao banco ou broker, portanto **não devem ser somadas entre workers**. Incluem Pix pendentes aguardando retry, mas não medem operações em revisão nem disponibilidade do worker. Uma amostra antiga não é prova de saúde; monitore também o horário da coleta e a prontidão.

As métricas de reservas consultam o PostgreSQL separadamente a cada 30 segundos quando há coletor inscrito. A contagem e a idade refletem a última coleta, não um snapshot contínuo; falhas são registradas e deixam a amostra anterior desatualizada. O custo de contar e procurar a reserva mais antiga cresce com os dados; avalie o plano e a contenção antes de usar em bases grandes. Os gauges são globais, sem identificadores, e não devem ser somados entre workers. O relógio do banco precisa estar sincronizado com o do Prometheus.

O tempo de entrega RabbitMQ é observado somente quando uma mensagem é recebida, não é a idade atual da mensagem mais antiga nem detecta uma fila parada. O timestamp tem resolução de segundos e depende dos relógios; retries e reprocessamentos o preservam, por isso uma mesma mensagem pode gerar várias amostras que incluem os atrasos anteriores. Uma nova publicação após falha antes da confirmação na Outbox gera outra cópia com novo timestamp. Timestamp ausente, zero ou futuro incrementa o contador de indisponibilidade e gera aviso, sem registrar idade zero artificial.

Com coletor inscrito nas métricas de reconciliação, cada worker consulta até 100 contas contábeis por ciclo de 30 segundos, incluindo contas internas. Cada lote compara a projeção com a soma das partidas de lançamentos confirmados em uma única consulta consistente; somente uma varredura completa emite as quatro métricas. Divergências também geram aviso sem identificadores de contas. Falhas do banco são registradas, descartam o progresso parcial e reiniciam a varredura; a última amostra pode ficar desatualizada. Monitore o horário de conclusão, o início da varredura e a ausência de amostras, além do número de divergências.

A varredura não é um snapshot único do banco: contas criadas ou alterações ocorridas entre lotes podem aparecer somente no próximo ciclo. O tempo para uma volta completa cresce com o número de contas; uma varredura inacabada não significa ausência de divergências. O monitor não verifica outros invariantes contábeis nem corrige saldos. Cada worker executa sua própria varredura e cada conta pode ter histórico extenso: os lotes limitam os registros retornados à aplicação, mas não o custo de somar o histórico no PostgreSQL. Avalie contenção e latência antes de usar em bases grandes.

As tags têm valores limitados, sem identificadores, chaves ou payloads; não há buffer de eventos na aplicação. As consultas de backlog agregam dados no banco, porém podem gerar custo em bases grandes. As medições de LOH abaixo não isolam o custo das métricas ou da reconciliação.

#### Prometheus e Grafana locais

Este conjunto opcional usa uma rede e volumes Compose próprios, separados do banco e broker existentes. O Prometheus recebe métricas OTLP/HTTP do worker a cada 15 segundos; o Grafana apresenta o painel `CoreBanking - Worker`. Execute na raiz do repositório, após conferir que as portas 9090 e 3000 estão livres:

```powershell
# Somente para volumes novos; preserve a senha fora do repositório.
$env:COREBANKING_GRAFANA_ADMIN_PASSWORD = [guid]::NewGuid().ToString('N')
docker compose -p corebanking-observability -f .\compose.observability.yaml up -d
```

Inicie o worker conforme as instruções anteriores, adicionando no terminal dele:

```powershell
$env:Metrics__Enabled = 'true'
$env:Metrics__OtlpEndpoint = 'http://127.0.0.1:9090'
dotnet run --project .\src\CoreBanking.Worker
```

O painel fica em `http://127.0.0.1:3000` e os alertas em `http://127.0.0.1:9090/alerts`. Para encerrar os containers, mantendo os volumes de dados, use `docker compose -p corebanking-observability -f .\compose.observability.yaml down`. A senha é obrigatória na configuração do Compose; ao reutilizar volumes existentes, defina a senha original em vez de gerar outra. Para portas diferentes, defina `COREBANKING_PROMETHEUS_PORT` e `COREBANKING_GRAFANA_PORT` e ajuste `Metrics__OtlpEndpoint`.

O Prometheus recebe dados sem autenticação e o Grafana permite leitura anônima; ambos são publicados somente em loopback e destinam-se exclusivamente a dados fictícios em máquina confiável. Outros usuários locais ainda podem acessá-los. A senha administrativa não deve ser compartilhada, e não há isolamento contra administradores Docker. A rede é separada das demais, mas não bloqueia saída para a internet. Não publique essas portas nem use essa configuração em produção. A retenção configurada é de 24 horas ou 256 MB de blocos TSDB, o que ocorrer primeiro; WAL e outros arquivos podem ocupar espaço adicional. Os volumes persistem após `down`.

Os alertas são demonstrações com limiares provisórios: backlog mais antigo acima de 5 minutos, falhas e retries de transferência, divergência contábil, reconciliação desatualizada e ausência de métricas de backlog. Reservas abertas há mais de 24 horas por 5 minutos geram alerta para investigação, **não expiram nem são finalizadas automaticamente**. Outro alerta detecta amostra de reservas com mais de 120 segundos ou ausente por 3 minutos. As regras ficam no Prometheus; **não há Alertmanager nem envio de notificações**. A ausência de métricas pode demorar vários minutos para ser detectada e não identifica individualmente workers indisponíveis. O uso de `max` pode ocultar um worker parado enquanto outro segue ativo; relógios incorretos, atrasos de exportação e dados antigos também afetam os alertas. Os contadores podem não detectar eventos ocorridos antes da primeira amostra. Uma varredura contábil longa pode gerar alerta de atraso, e ausência da primeira varredura não é coberta pelo alerta de reconciliação desatualizada. Use uma instância de observabilidade por banco/ambiente e não some os gauges globais de workers. A idade observada em entregas RabbitMQ não indica mensagens paradas.

O endpoint de métricas aceita somente origem HTTP em IP loopback literal, sem credenciais, caminho ou parâmetros; exportação desativada é o padrão. O SDK usa o mesmo limite de buffer OTLP descrito para tracing, com custo adicional de memória; não há garantia de entrega das métricas se o Prometheus estiver indisponível. `promtool test rules` pode validar as regras em `observability/alerts.test.yml`.

### Primeiro fluxo de uso

Com a API em execução no perfil HTTP padrão (`http://localhost:5027`), crie um cliente e use o identificador retornado para abrir uma conta:

```powershell
$customer = Invoke-RestMethod -Method Post -Uri http://localhost:5027/api/v1/customers -ContentType "application/json" -Body '{"name":"Cliente Fictício"}'
$body = @{ customerId = $customer.id } | ConvertTo-Json
$account = Invoke-RestMethod -Method Post -Uri http://localhost:5027/api/v1/accounts -ContentType "application/json" -Body $body
Invoke-RestMethod -Uri "http://localhost:5027/api/v1/accounts/$($account.id)"
```

O nome deve ter de 1 a 200 caracteres após remover espaços nas extremidades. Cada conta é criada em estado `Active` para um cliente existente, com saldo inicial zero. É possível criar múltiplas contas por cliente; ainda não há fechamento ou bloqueio. Não existe autenticação: a API é para demonstração local, não para exposição pública.

Para criar dados sintéticos e creditá-los via ledger, com a API em execução:

```powershell
.\scripts\seed-demo.ps1 -Count 3
```

O script cria novos clientes e contas a cada execução, usa nomes aleatórios explicitamente fictícios e deposita 100.000 centavos por conta. Não apaga dados; se houver falha, os recursos já criados permanecem e seus IDs são exibidos. Não gera CPF, chaves Pix ou dados de cartões.

Para demonstrar Pix ponta a ponta, inicie API, simulador e worker com o mesmo PostgreSQL e RabbitMQ, conforme as instruções acima. Então execute `.\scripts\demo-pix.ps1`. O script aceita apenas endereço local, exige prontidão, cria uma nova conta fictícia, deposita 100.000 centavos, recebe 12.000 e envia 5.000; aguarda confirmações, verifica comprovantes e saldo final de 107.000 centavos. A conta e os registros permanecem no banco, inclusive em caso de falha; use um banco isolado quando não quiser persistir a demonstração.

### Cenário de carga isolado

O teste abaixo cria um PostgreSQL temporário por Testcontainers, executa transferências concorrentes entre duas contas fictícias e verifica idempotência, saldos, Outbox, partidas balanceadas e reconciliação das projeções. Não usa ou apaga o banco do Compose. O padrão é 40 operações; o valor pode ser alterado de 1 a 10.000. Execute-o separadamente para evitar interferência de outros testes:

```powershell
$env:COREBANKING_LOAD_OPERATIONS = '1000'
dotnet test .\tests\CoreBanking.IntegrationTests --filter 'FullyQualifiedName~LoadScenarioTests' --logger 'console;verbosity=detailed'
Remove-Item Env:\COREBANKING_LOAD_OPERATIONS
```

O cenário usa TestServer no próprio processo, até oito requisições concorrentes em ciclo fechado, uma única conta de origem e logs desativados; ajusta o limite da API para não bloquear a carga. Não mede rede HTTP real, worker, simulador, mensagens RabbitMQ, rejeições, distribuição de latência ou recuperação sob carga. A média por minuto é extrapolada do intervalo observado, não prova vazão sustentada. O tamanho do LOH exibido corresponde ao último GC observado do processo inteiro de teste, não ao pico nem exclusivamente à aplicação.

Referência local de 26/11/2026: Windows 10.0.26200, Intel i5-1334U, SDK .NET 10.0.101, Docker Engine 29.8.2, PostgreSQL 18 Alpine; 1.000 transferências em 18,95 segundos, média extrapolada de 3.167/min, LOH observado de 885.152 para 1.376.944 bytes. Não é uma garantia nem valida a meta de 10.000/min. A medição inclui o processo de teste e depende de GC, máquina e ambiente.

Para exercitar tráfego durante uma queda e recuperação do RabbitMQ, execute separadamente:

```powershell
$env:COREBANKING_RECOVERY_SECONDS = '60'
dotnet test .\tests\CoreBanking.IntegrationTests --filter 'FullyQualifiedName~RecoveryLoadTests' --logger 'console;verbosity=detailed'
Remove-Item Env:\COREBANKING_RECOVERY_SECONDS
```

Esse cenário usa containers temporários de PostgreSQL e RabbitMQ, HTTP loopback via Kestrel e um worker real no processo de teste. Quatro produtores em ciclo fechado aguardam 200 ms após cada resposta; o teste interrompe o RabbitMQ, confirma transferências e Outbox pendente durante a interrupção, reinicia o broker, continua o tráfego e aguarda a drenagem integral da Outbox para a Inbox. Verifica contagens, saldos e invariantes do ledger. A duração mínima do tráfego é configurável de 10 a 120 segundos; há teto de 5.000 operações e o limite de entrada é ajustado para 6.000/min. O processo de teste hospeda cliente, API e worker, com logs da API desativados e logger reduzido no worker. Não são medidos Pix, falhas do banco, percentis, pico do LOH ou capacidade de produção.

Na mesma máquina de referência, com build Debug, 60,18 segundos de tráfego geraram 1.041 transferências; 7 foram observadas durante a interrupção, e drenagem e validação levaram 9,57 segundos após o tráfego. O LOH após o último GC observado foi de 754.024 para 852.432 bytes no processo inteiro. São observações de uma execução limitada e não estabelecem taxa máxima ou vazão sustentada de 10.000/min.

### Carga Pix com processos separados

Execute os cenários isoladamente, com Docker ativo:

```powershell
$env:COREBANKING_PIX_LOAD_SECONDS = '60'
dotnet test .\tests\CoreBanking.IntegrationTests --filter 'FullyQualifiedName~PixProcessLoadTests' --logger 'console;verbosity=detailed'
Remove-Item Env:\COREBANKING_PIX_LOAD_SECONDS
```

API, worker e simulador rodam como processos locais separados; PostgreSQL e RabbitMQ são containers temporários. Em testes separados, o simulador ou o worker é interrompido e reiniciado durante tráfego de quatro produtores em ciclo fechado, com pausa de 400 ms. O teste comprova aceitação e pendência/falha persistida durante a interrupção, reprocessa operações em revisão e confere confirmações, saldos e ledger. A duração mínima é de 10 a 60 segundos e há teto de 1.000 operações. Os percentis são limites superiores aproximados de aceitação HTTP, não de liquidação.

Opcionalmente, instale `dotnet-counters` compatível com .NET 10 em um diretório de ferramentas local e defina `COREBANKING_DOTNET_COUNTERS` com o caminho absoluto do executável antes do comando acima. A coleta é por processo, a cada segundo, com duração de tráfego configurada mais 30 segundos, e falha se terminar antes do tráfego. Ela informa o maior `loh-size` amostrado para API e worker no cenário de falha do simulador; no reinício do worker mede apenas a API. Esses valores refletem o tamanho do LOH após GCs observados, podem incluir tempo após o tráfego e **não são o pico absoluto** nem medem o processo do simulador. A coleta temporária é removida ao fim.

Exemplo no Windows, com a versão usada na medição:

```powershell
dotnet tool install dotnet-counters --version 10.0.750501 --tool-path "$env:TEMP\corebanking-tools"
$env:COREBANKING_DOTNET_COUNTERS = "$env:TEMP\corebanking-tools\dotnet-counters.exe"
$env:COREBANKING_PIX_LOAD_SECONDS = '60'
dotnet test .\tests\CoreBanking.IntegrationTests --filter 'FullyQualifiedName~PixProcessLoadTests' --logger 'console;verbosity=detailed'
Remove-Item Env:\COREBANKING_DOTNET_COUNTERS, Env:\COREBANKING_PIX_LOAD_SECONDS
```

Referência local de 26/11/2026, mesma máquina acima, build Release:

- Falha do simulador: 530 Pix em 60,22 s, 212 durante a indisponibilidade; p50 ≤ 50 ms, p95 ≤ 50 ms, p99 ≤ 500 ms. Máximo amostrado após GC: 98.384 bytes na API e 98.384 no worker, com 90 amostras cada.
- Falha do worker: 553 Pix em 60,24 s, 8 durante a indisponibilidade; p50 ≤ 50 ms, p95 ≤ 50 ms, p99 ≤ 100 ms. Máximo amostrado após GC: 98.384 bytes na API, com 90 amostras; worker não medido durante o reinício.

São valores de uma execução por cenário, sem rede representativa; não comprovam 10.000 requisições/minuto.

Medição adicional em 27/11/2026, na mesma máquina, build Debug, com métricas OTLP para Prometheus habilitadas no worker e tracing desativado pelo bloqueio Windows: quatro produtores, duração mínima configurada de 10 s.

- Falha do worker: 79 Pix em 10,63 s, 16 durante a interrupção; p50 ≤ 100 ms, p95 e p99 ≤ 1.000 ms. LOH após GC amostrado: API 98.384 bytes em 40 amostras; worker não medido durante reinício.
- Falha do simulador: 180 Pix em 36,91 s, 152 durante a interrupção; p50 ≤ 200 ms, p95 ≤ 500 ms e p99 acima do último limite finito de 10.000 ms. LOH após GC amostrado: API 98.384 bytes e worker 4.070.248 bytes, 40 amostras cada.

A duração efetiva superou a mínima no segundo cenário porque o teste aguardou as condições de interrupção e recuperação. A amostragem inclui período após o tráfego e não isola o custo do exportador. São execuções curtas e não comprovam a meta de 10.000/min nem capacidade sustentada.

## API

| Método | Endpoint | Finalidade |
| --- | --- | --- |
| `GET` | `/health` | Verificar se a API está em execução |
| `GET` | `/health/ready` | Verificar conectividade das dependências |
| `POST` | `/api/v1/customers` | Cadastrar cliente fictício |
| `GET` | `/api/v1/customers/{customerId}` | Consultar cliente |
| `POST` | `/api/v1/customers/{customerId}/access/{grant ou revoke}` | Administrar vínculo de cliente em OIDC |
| `POST` | `/api/v1/accounts` | Abrir conta |
| `GET` | `/api/v1/accounts/{accountId}` | Consultar conta e saldo em centavos (`balanceMinor`, moeda `BRL`) |
| `GET` | `/api/v1/accounts/{accountId}/statement` | Consultar extrato contábil paginado |
| `POST` | `/api/v1/deposits` | Depósito fictício; corpo `accountId`, `amountMinor` |
| `GET` | `/api/v1/deposits/{depositId}` | Consultar depósito |
| `POST` | `/api/v1/transfers` | Transferência interna; corpo `sourceAccountId`, `destinationAccountId`, `amountMinor` |
| `GET` | `/api/v1/transfers/{transferId}` | Consultar transferência |
| `POST` | `/api/v1/pix/keys` | Criar chave Pix fictícia |
| `GET` | `/api/v1/pix/keys/{id}` | Consultar chave Pix fictícia |
| `POST` | `/api/v1/pix/operations` | Criar operação Pix fictícia |
| `GET` | `/api/v1/pix/operations/{id}` | Consultar operação Pix |
| `GET` | `/api/v1/pix/operations/{id}/receipt` | Consultar comprovante Pix |
| `POST` | `/api/v1/pix/operations/{id}/retry` | Reprocessar operação em revisão |
| `POST` | `/api/v1/debit-cards` | Emitir cartão fictício para `accountId` |
| `GET` | `/api/v1/debit-cards/{id}` | Consultar cartão fictício |
| `POST` | `/api/v1/debit-cards/{id}/block` | Bloquear novas autorizações |
| `POST` | `/api/v1/debit-cards/{id}/unblock` | Desbloquear novas autorizações |
| `POST` | `/api/v1/debit-cards/{id}/authorizations` | Reservar valor em centavos (`amountMinor`) |
| `GET` | `/api/v1/debit-authorizations/{id}` | Consultar autorização e lançamentos |
| `GET` | `/api/v1/debit-authorizations/pending?accountId={id}` | Listar reservas abertas da conta, com cursor opcional |
| `POST` | `/api/v1/debit-authorizations/{id}/settle` | Liquidar integralmente uma reserva |
| `POST` | `/api/v1/debit-authorizations/{id}/cancel` | Cancelar uma reserva e liberar o saldo |

Clientes, contas, depósitos, transferências, cartões e autorizações de débito criados retornam `201 Created`; operações Pix aceitas e reprocessamentos retornam `202 Accepted`. Entradas inválidas retornam `400`. A criação de cliente e conta ainda não implementa idempotência.

### Cartão de débito fictício

O cartão é apenas um identificador associado à conta: não cria nem armazena número de cartão, CVV, validade, bandeira ou dados reais. Não há rede de pagamento, tarifas, fatura, crédito ou estorno de uma liquidação. O valor da autorização é inteiro em centavos, de 1 a 99.999.999.999.999.999.

Emissão e autorização exigem `Idempotency-Key` de 1 a 128 caracteres, sem espaços nas extremidades, com escopos independentes por conta e tipo de operação. Repetir a emissão retorna o mesmo cartão; repetir uma autorização com mesmo cartão e valor retorna a mesma operação e seu estado atual. Reutilizar a chave de autorização para outro cartão ou valor retorna `409`. Saldo insuficiente é persistido como `InsufficientFunds`, retorna `409` e continua recusado em replays mesmo se o saldo mudar; use uma nova chave para uma nova tentativa.

O campo `isBlocked` informa o bloqueio temporário. `block` e `unblock` não aceitam corpo, são idempotentes e, em OIDC, exigem perfil `financeiro` e vínculo com a conta. Mudanças efetivas são auditadas como `CardBlock` ou `CardUnblock`; repetições não geram eventos. Novas autorizações em cartão bloqueado retornam `409` sem persistir a tentativa: a mesma chave pode ser usada após desbloqueio. Replays de autorizações existentes preservam o resultado, e reservas anteriores ainda podem ser liquidadas ou canceladas. O bloqueio não é cancelamento definitivo nem reproduz todas as regras dos produtos reais.

Uma autorização aprovada fica `Authorized` e transfere o valor disponível para uma conta contábil interna de reserva. `settle` movimenta toda a reserva para compensação fictícia e `cancel` devolve todo o valor à conta; ambos não aceitam corpo. Repetir a mesma finalização retorna o estado existente, sem novos lançamentos; a ação oposta ou a finalização de saldo insuficiente retorna `409`. Em concorrência, somente uma finalização é aplicada. Cada mudança efetiva e seu evento de auditoria são transacionais.

**As reservas não expiram automaticamente:** permanecem bloqueadas até liquidação integral ou cancelamento manual. `GET /api/v1/debit-authorizations/pending?accountId={id}` lista somente autorizações `Authorized` daquela conta. A rota exige perfil `operador` e vínculo com a conta quando OIDC está ativo; conta inexistente ou sem vínculo retorna `404`. O tamanho padrão é 50, máximo 100; use `nextCursor.createdAt` e `nextCursor.id` como `beforeCreatedAt` e `beforeId` para paginar. A consulta não retorna uma contagem total nem inclui autorizações liquidadas, canceladas ou sem saldo. Há lançamentos de reserva e liberação no extrato. Para essa consulta, a migration `AddPendingDebitAuthorizationIndex` cria um índice parcial somente para autorizações abertas.

#### Procedimento operacional de reservas fictícias

1. Com perfil `operador` e vínculo de conta em OIDC, consulte `GET /api/v1/debit-authorizations/pending?accountId=<id>&pageSize=100`. Para cada página seguinte, envie `nextCursor.createdAt` codificado na URL como `beforeCreatedAt` e `nextCursor.id` como `beforeId`. As páginas não são snapshot: reservas podem mudar durante a consulta; reinicie-a para conferir mudanças recentes.
2. Consulte `GET /api/v1/debit-authorizations/<id>` e o extrato `GET /api/v1/accounts/<accountId>/statement`. Verifique conta, valor, estado e `reservationEntryId`. No banco, um operador autorizado pode conferir as partidas da reserva com a consulta abaixo: o lançamento deve estar confirmado, ter pelo menos duas partidas e soma zero. A conferência é somente leitura; não altere o ledger manualmente.

   ```sql
   SELECT e."Id", e."Posted", count(p."LedgerAccountId") AS partidas,
          COALESCE(sum(p."AmountMinor"), 0) AS soma_centavos
   FROM "LedgerEntries" e
   LEFT JOIN "LedgerPostings" p ON p."EntryId" = e."Id"
   WHERE e."Id" = '<reservationEntryId>'::uuid
   GROUP BY e."Id", e."Posted";
   ```

3. Após decisão operacional, com perfil `financeiro` e vínculo de conta, execute **uma** das ações sem corpo: `POST /api/v1/debit-authorizations/<id>/settle` para liquidação integral ou `POST /api/v1/debit-authorizations/<id>/cancel` para devolver integralmente a reserva. Um alerta ou a idade da reserva não autoriza automaticamente nenhuma ação.
4. Consulte novamente a autorização, o saldo e o extrato. Confirme estado `Settled` ou `Cancelled`, `finalizationEntryId` e lançamento balanceado usando a mesma consulta. A mesma finalização pode ser repetida sem novo lançamento; a ação oposta retorna `409`. Em concorrência, confira o estado final, pois outra requisição pode ter finalizado primeiro.
5. Consulte a auditoria pelo ID da autorização usando a consulta da seção **Auditoria operacional**: alterações efetivas geram `CardAuthorize` e `CardSettle` ou `CardCancel`. Repetições idempotentes não criam novo evento. Com autenticação local desativada, o ator é `LocalAnonymous`, sem identificação individual; use OIDC para identificar o executor.

A migration `AddDebitCard` foi aplicada ao banco local em 27/11/2026 e `AddPendingDebitAuthorizationIndex` em 01/12/2026, ambas após backup validado. `AddDebitCardBlocking` foi aplicada ao banco compartilhado em 04/12/2026 após backup restaurado e teste do script em cópia isolada. A migration prepara o banco, mas o bloqueio só é aplicado pelas instâncias atualizadas da API; versões anteriores não o impõem. Não reverta essa migration se houver cartões bloqueados ou auditoria de bloqueio/desbloqueio: a reversão é recusada para preservar o histórico. As migrations não são aplicadas automaticamente ao iniciar a API.

#### Referências de mercado

A amostra abaixo reúne dez produtos ou serviços de cartão brasileiros, **sem ordem de popularidade**: não foi encontrada fonte pública comparável que comprove os dez mais utilizados. As fontes descrevem produtos reais, frequentemente de crédito, e suas regras podem mudar; não são especificações deste cartão fictício.

| Referência | Funcionalidade documentada |
| --- | --- |
| [Nubank virtual](https://comunidade.nubank.com.br/duvidas/post/como-ativar-ou-bloquear-o-cartao-virtual-oGVkYAWDoxn58y0) | Ativação e bloqueio do cartão virtual |
| [Itaú](https://www.itau.com.br/atendimento-itau/para-voce/cartao-de-credito/como-faco-para-bloquear-cartao-de-credito-debito-ou-multiplo) | Bloqueio de cartão de crédito, débito ou múltiplo |
| [Ourocard-e](https://www.bb.com.br/site/pra-voce/cartoes-de-credito/ourocard-e/) | Cartões virtuais com limite, validade e quantidade de transações configuráveis |
| [Cartões CAIXA](https://www.caixa.gov.br/atendimento/aplicativos/app-cartoes/perguntas-frequentes/Paginas/default.aspx) | Bloqueio temporário; a fonte ressalva a função débito de cartões múltiplos |
| [Santander](https://www.santander.com.br/seguranca/bloqueio-imediato) | Bloqueio de cartão físico e online |
| [Bradesco virtual](https://banco.bradesco/html/classic/produtos-servicos/cartoes/cartaovirtual/) | Número virtual para compras online e fatura compartilhada |
| [Inter virtual](https://ajuda.inter.co/cartao/como-bloquear-meu-cartao-virtual) | Bloqueio independente do físico; recorrências seguem regras próprias |
| [C6 Bank](https://ajuda.c6bank.com.br/s/article/Como-realizar-o-bloqueio-tempor%C3%A1rio-do-cart%C3%A3o) | Bloqueio temporário de cartão físico ou virtual |
| [Mercado Pago](https://www.mercadopago.com.br/blog/bloquear-cartao-mercado-pago-app-perda) | Desativação e reativação de cartão |
| [PicPay Card](https://meajuda.picpay.com/hc/pt-br/articles/4412135764371-Como-bloquear-ou-desbloquear-meu-PicPay-Card-temporariamente) | Bloqueio temporário físico ou virtual |

O bloqueio de novas autorizações é o primeiro incremento aprovado. Limites por cartão, cartões virtuais independentes, recorrência e funcionalidades de crédito dependem de desenho e aprovação próprios.

### Extrato contábil

`GET /api/v1/accounts/{accountId}/statement` exige o perfil `operador` quando OIDC está ativo. Retorna `accountId`, `currency` (`BRL`), `items` e `nextCursor`; conta inexistente retorna `404`. Cada item contém `entryId`, `createdAt`, `description`, `amountMinor` e `reversesEntryId` (quando houver estorno). O valor positivo é crédito na conta e o negativo é débito; não há saldo após cada lançamento. Reservas e liberações Pix aparecem como partidas contábeis, enquanto operações sem lançamento confirmado não aparecem.

`pageSize` é opcional, padrão 50 e limitado a 1–100. Para obter a página seguinte, use os dois campos de `nextCursor` como parâmetros `beforeCreatedAt` e `beforeEntryId`, codificando a data para URL. Ambos devem ser informados juntos; parâmetros inválidos retornam `400`. A última página tem `nextCursor: null`. A consulta ordena por data de criação e identificador, ambos decrescentes, e carrega no máximo `pageSize + 1` partidas na aplicação.

O cursor não cria um snapshot entre requisições. Lançamentos confirmados depois de uma página podem ser omitidos se sua chave de ordenação ficar antes do cursor já percorrido; para vê-los, reinicie a consulta. A data é a criação do lançamento pela aplicação, não a hora de commit. O acesso ao extrato segue os vínculos de conta descritos acima. A migration adiciona índices para a consulta; o custo de ordenação no PostgreSQL depende do volume e do plano de execução.

## Testes

Os testes existentes cobrem a validação de domínio, o endpoint de saúde e o fluxo HTTP de cliente e conta com PostgreSQL isolado. Conforme os módulos forem implementados, serão adicionados:

- Testes unitários das regras de domínio.
- Testes de integração usando PostgreSQL real em container.
- Verificações de lançamentos balanceados e imutabilidade do ledger.
- Testes de idempotência, concorrência, duplicação e ordenação de mensagens.
- Testes de falha e recuperação da integração simulada.
- Testes de carga que comparem taxa de processamento, atraso de fila e consistência financeira.

## Organização inicial de diretórios

```text
src/
  CoreBanking.Api/
  CoreBanking.Domain/
  CoreBanking.Application/
  CoreBanking.Infrastructure/
  CoreBanking.Worker/
tests/
  CoreBanking.UnitTests/
  CoreBanking.IntegrationTests/
```

A organização poderá evoluir durante a implementação, preservando os limites modulares e a separação entre regras de domínio, casos de uso e infraestrutura.

## Status

**Implementação inicial.** Clientes, contas, ledger, depósitos, transferências, Pix e cartão de débito fictícios estão em desenvolvimento. O simulador não é uma integração real ou homologada. As entregas seguintes e seus critérios de aceite estão descritos no [Fluxo de desenvolvimento](./DEVELOPMENT_FLOW.md).

## Referências

- [Política de suporte do .NET](https://dotnet.microsoft.com/en-us/platform/support/policy/dotnet-core)
- [Versões suportadas do PostgreSQL](https://www.postgresql.org/support/versioning/)
- [Provedores do Entity Framework Core](https://learn.microsoft.com/en-us/ef/core/providers/)
- [Pix — Banco Central do Brasil](https://www.bcb.gov.br/estabilidadefinanceira/pix)
- [Open Finance — Banco Central do Brasil](https://www.bcb.gov.br/estabilidadefinanceira/openfinance)
