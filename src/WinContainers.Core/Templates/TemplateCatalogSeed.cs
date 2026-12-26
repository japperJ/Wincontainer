namespace WinContainers.Core.Templates;

/// <summary>
/// The bundled first-party entries served when neither the cache nor the remote
/// catalog is available.
/// </summary>
public static class TemplateCatalogSeed
{
    private const string ContainerNamePattern = "^[a-zA-Z0-9][a-zA-Z0-9_.-]{0,62}$";

    private const string NginxPinnedImage =
        "nginx:latest@sha256:d7651a0bea498cc758e97b83fd83bfd43971169f4a5ef8009ccda1cec48813e7";

    private const string RedisPinnedImage =
        "redis:latest@sha256:1a83f8503a70bf0197c8a1dbf96a12ade5954714e9170955cc6e9159431b7a71";

    private const string PostgresPinnedImage =
        "postgres:16@sha256:ce81150802644ddfac1db4da9e63be6f2a3818aa6ee98a7a28838aeea65dc37a";

    private const string N8nPinnedImage =
        "n8nio/n8n:latest@sha256:159f0a34add1ebc16dfc788997f2c2d7efafc505527ce735564245520df7d7b4";

    private const string HomeAssistantPinnedImage =
        "ghcr.io/home-assistant/home-assistant:stable@sha256:fa89e5dd48140095bf5294949a4c8fdf5fd1bcf25bd2ef5b94638a68a140bbae";

    public static IReadOnlyList<TemplateCatalogEntry> Entries { get; } =
    [
        new() { Name="Nginx", Description="Static web server", Category="Web", Image=NginxPinnedImage,
            Compose="services:\n  web:\n    image: nginx:latest\n    ports:\n      - \"18080:80\"",
            ContainerName="nginx-web", Website="https://nginx.org",
            Install = new()
            {
                SchemaVersion = TemplateInstallValidator.CurrentSchemaVersion,
                TemplateId = "nginx",
                Image = NginxPinnedImage,
                Services =
                [
                    new()
                    {
                        Name = "web",
                        ContainerName = "nginx-web",
                        Ports = [new() { Container = 80, Protocol = "tcp" }],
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
                        DefaultValue = "nginx-web",
                        MaxLength = 63,
                        Pattern = ContainerNamePattern,
                    },
                    new()
                    {
                        Name = "port",
                        Label = "Host port",
                        Type = "port",
                        Target = "host_port",
                        Required = false,
                        DefaultValue = "18080",
                        ServicePort = 80,
                    },
                ],
                Readiness = new() { Kind = "http", Port = 80, Path = "/", ExpectedStatus = 200 },
            } },
        new() { Name="Redis", Description="Cache and message broker", Category="Databases", Image=RedisPinnedImage,
            Compose="services:\n  redis:\n    image: redis:latest\n    ports:\n      - \"6379:6379\"",
            ContainerName="redis", Website="https://redis.io",
            Install = new()
            {
                SchemaVersion = TemplateInstallValidator.CurrentSchemaVersion,
                TemplateId = "redis",
                Image = RedisPinnedImage,
                Services =
                [
                    new()
                    {
                        Name = "cache",
                        ContainerName = "redis",
                        Ports = [new() { Container = 6379, Protocol = "tcp" }],
                        Volumes = [new() { Name = "redis-data", ContainerPath = "/data" }],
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
                        DefaultValue = "redis",
                        MaxLength = 63,
                        Pattern = ContainerNamePattern,
                    },
                    new()
                    {
                        Name = "port",
                        Label = "Host port",
                        Type = "port",
                        Target = "host_port",
                        Required = false,
                        DefaultValue = "6379",
                        ServicePort = 6379,
                    },
                    new()
                    {
                        Name = "volume",
                        Label = "Volume name",
                        Type = "volume_name",
                        Target = "volume_name",
                        Required = false,
                        DefaultValue = "redis-data",
                    },
                ],
                Readiness = new() { Kind = "tcp", Port = 6379 },
            } },
        new() { Name="Postgres", Description="Relational database", Category="Databases",
            Image=PostgresPinnedImage,
            ContainerName="postgres", Website="https://postgresql.org",
            Install = new()
            {
                SchemaVersion = TemplateInstallValidator.CurrentSchemaVersion,
                TemplateId = "postgres",
                Image = PostgresPinnedImage,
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
                        Pattern = ContainerNamePattern,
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
        new() { Name="Home Assistant", Description="Home automation platform", Category="Home", Image=HomeAssistantPinnedImage,
            Compose="services:\n  homeassistant:\n    image: ghcr.io/home-assistant/home-assistant:stable\n    ports:\n      - \"8123:8123\"\n    volumes:\n      - ./config:/config",
            ContainerName="homeassistant", Website="https://home-assistant.io",
            Install = new()
            {
                SchemaVersion = TemplateInstallValidator.CurrentSchemaVersion,
                TemplateId = "home-assistant",
                Image = HomeAssistantPinnedImage,
                Services =
                [
                    new()
                    {
                        Name = "homeassistant",
                        ContainerName = "homeassistant",
                        Ports = [new() { Container = 8123, Protocol = "tcp" }],
                        Volumes = [new() { Name = "homeassistant-config", ContainerPath = "/config" }],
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
                        DefaultValue = "homeassistant",
                        MaxLength = 63,
                        Pattern = ContainerNamePattern,
                    },
                    new()
                    {
                        Name = "port",
                        Label = "Host port",
                        Type = "port",
                        Target = "host_port",
                        Required = false,
                        DefaultValue = "8123",
                        ServicePort = 8123,
                    },
                    new()
                    {
                        Name = "volume",
                        Label = "Volume name",
                        Type = "volume_name",
                        Target = "volume_name",
                        Required = false,
                        DefaultValue = "homeassistant-config",
                    },
                ],
                Readiness = new() { Kind = "http", Port = 8123, Path = "/", ExpectedStatus = 200 },
            } },
        new() { Name="n8n", Description="Workflow automation", Category="Automation", Image=N8nPinnedImage,
            Compose="services:\n  n8n:\n    image: n8nio/n8n:latest\n    ports:\n      - \"5678:5678\"\n    environment:\n      N8N_HOST: localhost\n      N8N_PORT: 5678\n    volumes:\n      - n8n_data:/home/node/.n8n",
            ContainerName="n8n", Website="https://n8n.io",
            Install = new()
            {
                SchemaVersion = TemplateInstallValidator.CurrentSchemaVersion,
                TemplateId = "n8n",
                Image = N8nPinnedImage,
                Services =
                [
                    new()
                    {
                        Name = "n8n",
                        ContainerName = "n8n",
                        Ports = [new() { Container = 5678, Protocol = "tcp" }],
                        Volumes = [new() { Name = "n8n-data", ContainerPath = "/home/node/.n8n" }],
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
                        DefaultValue = "n8n",
                        MaxLength = 63,
                        Pattern = ContainerNamePattern,
                    },
                    new()
                    {
                        Name = "port",
                        Label = "Host port",
                        Type = "port",
                        Target = "host_port",
                        Required = false,
                        DefaultValue = "5678",
                        ServicePort = 5678,
                    },
                    new()
                    {
                        Name = "volume",
                        Label = "Volume name",
                        Type = "volume_name",
                        Target = "volume_name",
                        Required = false,
                        DefaultValue = "n8n-data",
                    },
                ],
                Readiness = new() { Kind = "http", Port = 5678, Path = "/healthz", ExpectedStatus = 200 },
            } },
    ];
}
