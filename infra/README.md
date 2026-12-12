# Infrastructure as code: Terraform, Bicep and App Service

[scripts/azure/deploy.ps1](../scripts/azure/deploy.ps1) builds the stack step by step with `az` CLI commands. This
folder also defines the same stack with two declarative tools; a third folder deploys the same app to App Service
instead of Container Apps ([below](#terraform-app-service)):

| Folder | Tool | Resource group | Region |
|---|---|---|---|
| [terraform/](terraform/) | Terraform 1.17, `azurerm` 4.x + `azapi` 2.x | `rg-custimp-terraform` | North Europe |
| [bicep/](bicep/) | Bicep, `az deployment group create` | `rg-custimp-bicep` | North Europe |
| [terraform-appservice/](terraform-appservice/) | Terraform 1.17, `azurerm` 4.x + `azapi` 2.x; App Service | `rg-custimp-appservice` | Sweden Central (apps), UK South (data) |

Each stack has its own PostgreSQL, registry, Key Vault, managed identity and file share; the app names are separate
too (`ca-tf-*`, `ca-bcp-*`). The only shared piece is the Container Apps environment (`cae-custimp`): a Free Trial
subscription allows only one environment in total (`MaxNumberOfGlobalEnvironmentsInSubExceeded`; the quota request
was rejected with `ResourceNotAvailableForOffer`), and that environment belongs to the `az` CLI stack. Terraform and
Bicep only read the environment; each adds a file share registration to it under its own name (`uploads-tf`,
`uploads-bicep`). They do not touch the running apps, and deleting one stack does not affect the others.

On the first attempt, Sweden Central returned `RegionalAllocationFailed` (no capacity) for PostgreSQL B1ms; since the
environment is in North Europe, the apps have to be there as well.

Neither tool builds images or runs a job. Those two tasks live in shared scripts:

- [scripts/push-images.ps1](scripts/push-images.ps1): builds the four images locally and pushes them to the registry.
- [scripts/run-migrator.ps1](scripts/run-migrator.ps1): starts the Migrator job and waits for it to finish; Api and
  Worker start after the schema is in place.

## Terraform

```powershell
cd infra\terraform
$env:ARM_SUBSCRIPTION_ID = az account show --query id -o tsv
terraform init
terraform plan -var "image_tag=$(git rev-parse --short HEAD)" -out tfplan
terraform apply tfplan
terraform output web_url
terraform output -raw seed_admin_password
```

The flow is a single command: `terraform_data` resources call the image script and the Migrator in the right order
(role assignments, images, Migrator, then the apps).

- Passwords are generated with `random_password` and live only in the local state file; `*.tfstate` is not committed.
  For team use, the state would be kept in an Azure Storage backend with locking.
- Key Vault secrets are written through Resource Manager with `azapi` (as Bicep does). This way, whoever runs
  Terraform does not need a separate data-plane role on the vault.
- To delete: `terraform destroy -var "image_tag=..."`. The vault is purged on deletion, so its name can be reused
  right away.

## Bicep

```powershell
powershell -File infra\bicep\deploy.ps1
```

[main.bicep](bicep/main.bicep) is applied in three passes; each pass is incremental and keeps what the previous one
created:

1. `imageTag` empty: database, registry, identity, vault, storage, environment.
2. `imageTag` set: the Migrator job is added; the script runs the job.
3. `deployApps=true`: Worker, Api and Web are added.

- The Key Vault is the [keyvault.bicep](../scripts/azure/keyvault.bicep) module used by the `az` CLI stack.
- Passwords are generated on the first run, kept in `infra/bicep/.env` (not committed) and sent to Azure only as
  `@secure()` parameters.
- To delete: first the apps and the job (they run in the shared environment, but their resource group is
  `rg-custimp-bicep`), then the share registration in the environment:

  ```powershell
  az group delete --name rg-custimp-bicep --yes
  az containerapp env storage remove -g rg-customerimport-demo -n cae-custimp --storage-name uploads-bicep --yes
  ```

  The vault stays in soft-delete for 7 days.

## Terraform: App Service

[terraform-appservice/](terraform-appservice/) deploys the same application to **Azure App Service** instead of
Container Apps: Api, Web and Worker on one Linux App Service plan (`B2`), the Migrator in Azure Container Instances.
It shares nothing with the other stacks and has its own resource group (`rg-custimp-appservice`); the apps run in
Sweden Central and the data side in UK South. Images are built inside the registry with `az acr build`, so no Docker is needed.

```bash
cd infra/terraform-appservice
export ARM_SUBSCRIPTION_ID=$(az account show --query id -o tsv)
terraform init
terraform plan -var "image_tag=$(git rev-parse --short HEAD)" -out tfplan
terraform apply tfplan
```

Architecture, deployment steps, region and plan choice, and the diagrams:
[docs/azure-app-service.md](../docs/azure-app-service.md). Teardown: `terraform destroy -var "image_tag=..."`; it is
independent of the other stacks.

## Teardown order

The shared environment lives in `rg-customerimport-demo`, and the apps of the other two stacks run inside it. So
Terraform and Bicep are deleted first, and the `az` CLI stack last:

```powershell
# 1. Terraform (also removes the uploads-tf registration from the environment)
cd infra\terraform; terraform destroy -var "image_tag=$(git rev-parse --short HEAD)"; cd ..\..
# 2. Bicep
az group delete --name rg-custimp-bicep --yes
az containerapp env storage remove -g rg-customerimport-demo -n cae-custimp --storage-name uploads-bicep --yes
# 3. az CLI stack and the environment
az group delete --name rg-customerimport-demo --yes --no-wait
```

## Terraform vs. Bicep

| | Terraform | Bicep |
|---|---|---|
| State | Its own state file; the plan compares state with Azure | No state; Azure itself is the source, `what-if` shows the diff |
| Scope | Multi-cloud, through provider plugins | Azure only; compiles to ARM JSON |
| New Azure features | Waits for a provider release (immediately with `azapi`) | Day one, with the ARM API version |
| Deletion | `terraform destroy` deletes everything in state | The resource group must be deleted (or use deployment stacks) |
| Ordering and external steps | `terraform_data` + `local-exec` in a single flow | The script manages the passes |
