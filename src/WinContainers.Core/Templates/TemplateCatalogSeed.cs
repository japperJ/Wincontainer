namespace WinContainers.Core.Templates;

/// <summary>
/// The bundled first-party entries served when neither the cache nor the remote
/// catalog is available.
/// </summary>
public static class TemplateCatalogSeed
{
    public static IReadOnlyList<TemplateCatalogEntry> Entries { get; } =
    [
        new() { Name="Nginx", Description="Static web server", Category="Web", Image="nginx:latest",
            Compose="services:\n  web:\n    image: nginx:latest\n    ports:\n      - \"8080:80\"",
            ContainerName="nginx-web", Website="https://nginx.org" },
        new() { Name="Redis", Description="Cache and message broker", Category="Databases", Image="redis:latest",
            Compose="services:\n  redis:\n    image: redis:latest\n    ports:\n      - \"6379:6379\"",
            ContainerName="redis", Website="https://redis.io" },
        new() { Name="Postgres", Description="Relational database", Category="Databases",
            Image="postgres:16@sha256:ce81150802644ddfac1db4da9e63be6f2a3818aa6ee98a7a28838aeea65dc37a",
            ContainerName="postgres", Website="https://postgresql.org",
            Install = new()
            {
                SchemaVersion = TemplateInstallValidator.CurrentSchemaVersion,
                TemplateId = "postgres",
                Image = "postgres:16@sha256:ce81150802644ddfac1db4da9e63be6f2a3818aa6ee98a7a28838aeea65dc37a",
                Services =
                [
                    new()
                    {
                        Name = "db",
                        ContainerName = "postgres",
                        Ports = [new() { Container = 5432, Protocol = "tcp" }],
                        Volumes = [new() { Name = "postgres-data", ContainerPath = "/var/lib/postgresql/data" }],
                    },
                ],
                Parameters =
                [
                    new()
                    {
                        Name = "container_name",
                        Label = "Container name",
                        Type = "string",
                        Target = "container_name",
                        Required = false,
                        DefaultValue = "postgres",
                        MaxLength = 63,
                        Pattern = "^[a-zA-Z0-9][a-zA-Z0-9_.-]{0,62}$",
                    },
                    new()
                    {
                        Name = "port",
                        Label = "Host port",
                        Type = "port",
                        Target = "host_port",
                        Required = false,
                        DefaultValue = "5432",
                        ServicePort = 5432,
                    },
                    new()
                    {
                        Name = "volume",
                        Label = "Volume name",
                        Type = "volume_name",
                        Target = "volume_name",
                        Required = false,
                        DefaultValue = "postgres-data",
                    },
                ],
                Secrets = [new() { Name = "POSTGRES_PASSWORD", Label = "PostgreSQL superuser password" }],
                Readiness = new() { Kind = "tcp", Port = 5432 },
            } },
        new() { Name="Portainer", Description="Container management UI", Category="Management", Image="portainer/portainer-ce:latest",
            Compose="services:\n  portainer:\n    image: portainer/portainer-ce:latest\n    ports:\n      - \"9000:9000\"\n    volumes:\n      - /var/run/docker.sock:/var/run/docker.sock",
            ContainerName="portainer", Website="https://portainer.io" },
        new() { Name="Home Assistant", Description="Home automation platform", Category="Home", Image="ghcr.io/home-assistant/home-assistant:stable",
            Compose="services:\n  homeassistant:\n    image: ghcr.io/home-assistant/home-assistant:stable\n    ports:\n      - \"8123:8123\"\n    volumes:\n      - ./config:/config",
            ContainerName="homeassistant", Website="https://home-assistant.io" },
        new() { Name="n8n", Description="Workflow automation", Category="Automation", Image="n8n/n8n:latest",
            Compose="services:\n  n8n:\n    image: n8n/n8n:latest\n    ports:\n      - \"5678:5678\"\n    environment:\n      N8N_HOST: localhost\n      N8N_PORT: 5678\n    volumes:\n      - n8n_data:/home/node/.n8n",
            ContainerName="n8n", Website="https://n8n.io" },
    ];
}
