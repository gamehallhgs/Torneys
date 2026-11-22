using Xunit;

namespace GameHall.Api.IntegrationTests;

/// <summary>
/// As classes que arrancam a API inteira (WebApplicationFactory) configuram-na por variáveis de ambiente do
/// processo, por isso não podem correr ao mesmo tempo: ficam todas nesta coleção, uma de cada vez.
/// </summary>
[CollectionDefinition("Api", DisableParallelization = true)]
public sealed class ApiCollection;
