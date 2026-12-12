# Azure App Service deployment (Terraform)

Besides the Container Apps stacks, the application was deployed once to **Azure App Service**. The code is in
[infra/terraform-appservice/](../infra/terraform-appservice/); it shares no resource with the other stacks.

![Customer CSV import on Azure App Service](diagrams/azure-app-service-architecture.svg)

The diagram's source is [diagrams/azure-app-service-architecture.html](diagrams/azure-app-service-architecture.html)
(open it in a browser). Icons are Microsoft's [Azure architecture icons](https://learn.microsoft.com/azure/architecture/icons/).

## Components

| Component | Azure service | Notes |
|---|---|---|
| Api, Web, Worker | Three Linux container web apps on one App Service plan (`B2`: 2 vCPU, 3.5 GB) | Always On; one instance each |
| Migrator | Azure Container Instances (`restart_policy = Never`) | Runs once and stops with exit code 0 |
| Database | Azure Database for PostgreSQL Flexible Server 17, `B1ms` | Password auth, TLS required |
| Uploaded files | Azure Files share at `/data/uploads` in the Api and the Worker | The Compose `uploads` volume's counterpart |
| Images | Azure Container Registry (Basic, admin user off) | Built inside the registry with `az acr build` |
| Secrets | Key Vault (RBAC) | App settings hold `@Microsoft.KeyVault(SecretUri=...)`, not values |
| Identity | One user-assigned managed identity | `AcrPull` on the registry, `Key Vault Secrets User` on the vault |

Resource group `rg-custimp-appservice`. The plan and its three apps run in **Sweden Central**; the database, registry,
vault, storage and the Migrator in **UK South** (why: [Region and plan](#region-and-plan)).

## How the deployment runs

![One terraform apply, four steps](diagrams/azure-app-service-deploy-steps.svg)

```bash
cd infra/terraform-appservice
export ARM_SUBSCRIPTION_ID=$(az account show --query id -o tsv)
terraform init
terraform plan -var "image_tag=$(git rev-parse --short HEAD)" -out tfplan
terraform apply tfplan
terraform output web_url
terraform output -raw seed_admin_password
```

Only `az login` and Terraform 1.9+ are needed; no Docker.

1. **Infrastructure:** PostgreSQL, the registry, Key Vault and four secrets (written with `azapi` through Resource
   Manager), the storage account and share, the identity and its two role assignments, the App Service plan.
2. **Images:** `terraform_data` + `local-exec` builds the four images inside the registry with
   `az acr build --platform linux/amd64`. An ARM Mac gets the x64 images App Service runs. The command is a plain
   `az ... && az ...` line that works under `/bin/sh` and Windows `cmd`.
3. **Migrator:** a Container Instances group; Terraform waits with `az resource wait` until the group is
   `Succeeded`. A failed run times the 15-minute wait out and stops the apply. Its log:
   `az container logs -g rg-custimp-appservice -n ci-custimp-migrator`.
4. **Apps:** Worker and Api after the Migrator, Web after the images.

Teardown: `terraform destroy -var "image_tag=..."`. It touches nothing shared, so it is independent of the other stacks.

## Compared with Container Apps

| | Container Apps stacks | App Service stack |
|---|---|---|
| Worker | Container app without ingress | Web app; answers `GET /health/live` because App Service restarts a container that answers nothing |
| Migrator | Container Apps Job | Container Instances (App Service does not run one-off jobs) |
| Secrets | Container Apps secret linked to the vault | Key Vault reference in app settings; secure environment variables for the Migrator |
| Image build | Local `docker build` + `docker push` | `az acr build` inside the registry |
| Scale and cost | Consumption-based | Fixed plan; B2 about $26 a month |
| Blazor circuit | Ingress carries the WebSocket | `websockets_enabled = true`, ARR affinity on |

## Changes in the code for this deployment

- **Worker health endpoint** ([Program.cs](../src/CustomerImport.Worker/Program.cs)): the Worker starts with
  `WebApplication.CreateBuilder` instead of `Host.CreateApplicationBuilder` and serves only `GET /health/live`. The
  job loop, its services and the shutdown timeout are unchanged; Compose does not publish the port.
- **Two security patches:** CVE-2026-128145 and CVE-2026-136568, published on 2026-12-10, made the NuGet audit fail
  the build (`TreatWarningsAsErrors`). `Microsoft.Bcl.Cryptography` (via JwtBearer) and
  `Microsoft.Extensions.Validation` (via MudBlazor) are pinned to the patched 10.0.16.
- **`infra/` in `.dockerignore`:** `az acr build` was uploading Terraform's `.terraform/` provider folder (641 MB)
  with every image. The images use nothing from `infra/`.

## Region and plan

A single region was tried first. It needs App Service quota and PostgreSQL `B1ms` capacity and must accept new
resources from the subscription. A quota that the Quota API reports as open guarantees none of that:

| Region | App Service plan | PostgreSQL B1ms | Outcome |
|---|---|---|---|
| Sweden Central | Created | `RegionalAllocationFailed` (no capacity) | Plan and apps here |
| UK South | Quota API says 30, App Service enforces 0 (B1, B2, S1, P0v3, P1v3) | Created in 5 min 9 s | Data side here |
| West Europe | — | — | Every resource refused: `RequestDisallowedByAzure`, "The selected region is currently not accepting new customers" |
| North Europe | Quota 0 | Available | Not usable |

A limit request for UK South failed with `QuotaReductionNotSupported`, because the Quota API already believes the
limit is 30; only a support request can close that gap. Terraform therefore has two region variables, `location`
(UK South) and `app_location` (Sweden Central), and the apps reach the database across regions over TLS. The cost was
measured: the 10,000-row sample took 14.4 s here and 1.87 s on the single-region Container Apps stack. When a region
offers both, `app_location = location` is enough.

Plan `B2`: two cores for three .NET processes, about $26 a month. `B1` has one core and 1.75 GB for three
processes; `P0v3` costs about $65 a month for one vCPU. Prices from the Azure Retail Prices API, Linux, December 2026.

The subscription was a **Free Trial** for the first deployments, with an App Service quota of 0 in every region;
the quota opened after the upgrade to Pay-As-You-Go.

## Result

Deployed and checked end to end on 2026-12-12: all three apps `Running`, the Migrator container exited with 0, Api
`/health/ready` (PostgreSQL and the file share) and the Worker's `/health/live` returned 200, app settings held vault
references and no registry password, the CORS preflight allowed the Web origin, and the 10,000-row sample imported
as 9,500 / 300 / 200, the same as locally. A `terraform plan` after the apply reported `No changes`.

Not verified: a browser sign-in through the Web UI, and the Worker's own log lines (container log collection was not
turned on).

## Known shortcuts

Kept simple on purpose for a demo:

- PostgreSQL uses password auth, with a `0.0.0.0` (Azure services) firewall rule.
- The file share is mounted with the storage account key.
- One identity pulls images and reads secrets.
- Terraform state is local; a team would use a locked Azure Storage backend.
- Default `*.azurewebsites.net` host names, no custom domain.
- Apps and database sit in different regions (above); production would use one region and private networking
  (VNet integration and private endpoints).
