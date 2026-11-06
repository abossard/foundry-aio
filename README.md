# Foundry showcase

A React and ASP.NET Core app for exploring Azure AI Foundry agents and tools, deployed with the Azure Developer CLI.

## Capabilities

- **Prompt agent** with Foundry-managed conversation history ([FoundryGateway.cs](src/Showcase.Api/FoundryGateway.cs)).
- **Search grounded answers** over a [synthetic catalog](src/Showcase.Api/Catalog.cs) in Azure AI Search ([SearchService.cs](src/Showcase.Api/SearchService.cs)).
- **MCP tool** and **agent-to-agent** catalog, served by the same app at `/mcp` and `/a2a` ([McpServer.cs](src/Showcase.Api/McpServer.cs), [A2aEndpoint.cs](src/Showcase.Api/A2aEndpoint.cs)).
- **Hosted agent** running [custom code](src/Showcase.Hosted) in Foundry, with a managed Skill and Toolbox and session notes ([HostedAgentService.cs](src/Showcase.Api/HostedAgentService.cs)).
- **Reports**: [batch evaluation](src/Showcase.Api/EvaluationService.cs), [one-shot routine](src/Showcase.Api/RoutineService.cs) and [hosted-code tracing](src/Showcase.Api/HostedTracingService.cs).

The app creates its Foundry agents, Search index, evaluation and routine at startup ([SetupService.cs](src/Showcase.Api/SetupService.cs)) and retries failed steps every 30 seconds. `GET /api/health` shows each step's status. Disable steps with comma-separated IDs in `SHOWCASE_SKIP_SETUP`, for example `azd env set SHOWCASE_SKIP_SETUP identity-routine,batch-evaluation`.

## Deploy

Requires the [Azure Developer CLI](https://learn.microsoft.com/azure/developer/azure-developer-cli/install-azd) and OpenSSL.

```sh
azd auth login
azd up
```

`azd up` creates the resource group `rg-<environment>`, builds the image in Azure Container Registry and deploys it to Container Apps. The first run generates `SHOWCASE_ACCESS_KEY` and `MCP_API_KEY` in the azd environment. Open the site with the key in the URL fragment:

```sh
echo "$(azd env get-value SHOWCASE_URL)/#access_key=$(azd env get-value SHOWCASE_ACCESS_KEY)"
```

Anyone with the key can make billable model calls. Remove everything with `azd down --purge`.

## Develop

```sh
npm ci --prefix src/Showcase.Web
npm run build --prefix src/Showcase.Web
dotnet test tests/Showcase.Api.Tests
dotnet test tests/Showcase.Hosted.Tests
```

See the [glossary](GLOSSARY.md) for domain terms.
