# The customer import stack on Azure App Service, as Terraform. Same pieces as infra/terraform (database, registry,
# identity, vault, file share), in a resource group of its own and with nothing shared with the other stacks. The Api,
# the Web and the Worker run as three container web apps on one App Service plan (apps.tf); the Migrator runs once in
# Azure Container Instances.

data "azurerm_client_config" "current" {}

# Registry, storage, vault, database and web app names must be unique across Azure, hence the random suffix.
resource "random_string" "suffix" {
  length  = 6
  upper   = false
  special = false
}

# PostgreSQL wants three character classes in the admin password.
resource "random_password" "postgres" {
  length      = 32
  special     = false
  min_upper   = 1
  min_lower   = 1
  min_numeric = 1
}

resource "random_password" "jwt_signing_key" {
  length  = 64
  special = false
}

resource "random_password" "seed_admin" {
  length  = 24
  special = false
}

resource "random_password" "seed_operator" {
  length  = 24
  special = false
}

locals {
  suffix            = random_string.suffix.result
  postgres_database = "customer_import"
  postgres_user     = "customer_import"
  uploads_share     = "uploads"
  uploads_path      = "/data/uploads"
  registry_server   = azurerm_container_registry.main.login_server

  # Repository paths of the four images, without the registry (App Service takes the registry separately).
  image_names = {
    for service in ["api", "worker", "migrator", "web"] :
    service => "${service}:${var.image_tag}"
  }

  tags = {
    stack = "terraform-appservice"
  }
}

resource "azurerm_resource_group" "main" {
  name     = var.resource_group_name
  location = var.location
  tags     = local.tags
}

# --- Database ---------------------------------------------------------------------------------------------------

resource "azurerm_postgresql_flexible_server" "main" {
  name                          = "psql-custimp-as-${local.suffix}"
  resource_group_name           = azurerm_resource_group.main.name
  location                      = azurerm_resource_group.main.location
  version                       = "17"
  sku_name                      = "B_Standard_B1ms"
  storage_mb                    = 32768
  administrator_login           = local.postgres_user
  administrator_password        = random_password.postgres.result
  public_network_access_enabled = true
  tags                          = local.tags

  lifecycle {
    # Azure picks the zone when none is given; without this every plan would try to move the server.
    ignore_changes = [zone]
  }
}

resource "azurerm_postgresql_flexible_server_database" "main" {
  name      = local.postgres_database
  server_id = azurerm_postgresql_flexible_server.main.id
  charset   = "UTF8"
  collation = "en_US.utf8"
}

# 0.0.0.0 - 0.0.0.0: any Azure service may connect (App Service and Container Instances included); TLS and the
# password protect it, as in the other stacks.
resource "azurerm_postgresql_flexible_server_firewall_rule" "azure_services" {
  name             = "AllowAllAzureServices"
  server_id        = azurerm_postgresql_flexible_server.main.id
  start_ip_address = "0.0.0.0"
  end_ip_address   = "0.0.0.0"
}

# --- Registry and the identity every app runs as ------------------------------------------------------------------

resource "azurerm_container_registry" "main" {
  name                = "crcustimpas${local.suffix}"
  resource_group_name = azurerm_resource_group.main.name
  location            = azurerm_resource_group.main.location
  sku                 = "Basic"
  admin_enabled       = false
  tags                = local.tags
}

resource "azurerm_user_assigned_identity" "apps" {
  name                = "id-custimp-as"
  resource_group_name = azurerm_resource_group.main.name
  location            = azurerm_resource_group.main.location
  tags                = local.tags
}

resource "azurerm_role_assignment" "acr_pull" {
  scope                = azurerm_container_registry.main.id
  role_definition_name = "AcrPull"
  principal_id         = azurerm_user_assigned_identity.apps.principal_id
  principal_type       = "ServicePrincipal"
}

# --- Key Vault ----------------------------------------------------------------------------------------------------

resource "azurerm_key_vault" "main" {
  name                       = "kv-custimp-as-${local.suffix}"
  resource_group_name        = azurerm_resource_group.main.name
  location                   = azurerm_resource_group.main.location
  tenant_id                  = data.azurerm_client_config.current.tenant_id
  sku_name                   = "standard"
  rbac_authorization_enabled = true
  soft_delete_retention_days = 7
  purge_protection_enabled   = false
  tags                       = local.tags
}

locals {
  secret_values = {
    "postgres-connection"    = "Host=${azurerm_postgresql_flexible_server.main.fqdn};Database=${local.postgres_database};Username=${local.postgres_user};Password=${random_password.postgres.result};SslMode=Require"
    "jwt-signing-key"        = random_password.jwt_signing_key.result
    "seed-admin-password"    = random_password.seed_admin.result
    "seed-operator-password" = random_password.seed_operator.result
  }
}

# Keys only in for_each: Terraform refuses a sensitive map there.
resource "azapi_resource" "secret" {
  for_each  = toset(["postgres-connection", "jwt-signing-key", "seed-admin-password", "seed-operator-password"])
  type      = "Microsoft.KeyVault/vaults/secrets@2023-07-01"
  name      = each.key
  parent_id = azurerm_key_vault.main.id

  sensitive_body = {
    properties = {
      value = local.secret_values[each.key]
    }
  }
}

resource "azurerm_role_assignment" "secrets_user" {
  scope                = azurerm_key_vault.main.id
  role_definition_name = "Key Vault Secrets User"
  principal_id         = azurerm_user_assigned_identity.apps.principal_id
  principal_type       = "ServicePrincipal"
}

# --- Uploads share ------------------------------------------------------------------------------------------------

resource "azurerm_storage_account" "main" {
  name                            = "stcustimpas${local.suffix}"
  resource_group_name             = azurerm_resource_group.main.name
  location                        = azurerm_resource_group.main.location
  account_tier                    = "Standard"
  account_replication_type        = "LRS"
  min_tls_version                 = "TLS1_2"
  allow_nested_items_to_be_public = false
  tags                            = local.tags
}

resource "azurerm_storage_share" "uploads" {
  name               = local.uploads_share
  storage_account_id = azurerm_storage_account.main.id
  quota              = 5
}

# --- Images -------------------------------------------------------------------------------------------------------

# Terraform does not build images. `az acr build` builds them in the registry itself (linux/amd64, which App Service
# runs), so the machine running Terraform needs neither Docker nor an x64 CPU. A plain `az ... && az ...` line runs
# the same under /bin/sh and Windows cmd. It waits for both role assignments, so the minutes the builds take also give
# them time to reach the registry and the vault before the first app starts.
resource "terraform_data" "images" {
  triggers_replace = [var.image_tag, azurerm_container_registry.main.id]

  provisioner "local-exec" {
    working_dir = "${path.module}/../.."
    command = join(" && ", [
      for service in ["Api", "Worker", "Migrator", "Web"] :
      "az acr build --registry ${azurerm_container_registry.main.name} --platform linux/amd64 --image ${local.image_names[lower(service)]} --file src/CustomerImport.${service}/Dockerfile --no-logs --only-show-errors ."
    ])
  }

  depends_on = [azurerm_role_assignment.acr_pull, azurerm_role_assignment.secrets_user]
}
