# The customer import stack on Azure Container Apps, as Terraform. Same shape as scripts/azure/deploy.ps1, in its own
# resource group with its own database, registry, identity, vault and storage. The one shared piece is the Container
# Apps environment (see variables.tf), which this stack reads but does not own.

data "azurerm_client_config" "current" {}

# Registry, storage, vault and database names must be unique across Azure, hence the random suffix.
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

  images = {
    for service in ["api", "worker", "migrator", "web"] :
    service => "${local.registry_server}/${service}:${var.image_tag}"
  }

  tags = {
    stack = "terraform"
  }
}

resource "azurerm_resource_group" "main" {
  name     = var.resource_group_name
  location = var.location
  tags     = local.tags
}

# --- Database ---------------------------------------------------------------------------------------------------

resource "azurerm_postgresql_flexible_server" "main" {
  name                          = "psql-custimp-tf-${local.suffix}"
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

# 0.0.0.0 - 0.0.0.0: any Azure service may connect; TLS and the password protect it (as in the az CLI stack).
resource "azurerm_postgresql_flexible_server_firewall_rule" "azure_services" {
  name             = "AllowAllAzureServices"
  server_id        = azurerm_postgresql_flexible_server.main.id
  start_ip_address = "0.0.0.0"
  end_ip_address   = "0.0.0.0"
}

# --- Registry and the identity every app runs as ------------------------------------------------------------------

resource "azurerm_container_registry" "main" {
  name                = "crcustimptf${local.suffix}"
  resource_group_name = azurerm_resource_group.main.name
  location            = azurerm_resource_group.main.location
  sku                 = "Basic"
  admin_enabled       = false
  tags                = local.tags
}

resource "azurerm_user_assigned_identity" "apps" {
  name                = "id-custimp-tf"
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
  name                       = "kv-custimp-tf-${local.suffix}"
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
  name                            = "stcustimptf${local.suffix}"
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

# --- Container Apps environment (shared, read only) ---------------------------------------------------------------

# Owned by the az CLI stack; Terraform only reads it. `terraform destroy` never touches it.
data "azurerm_container_app_environment" "shared" {
  name                = var.environment_name
  resource_group_name = var.environment_resource_group
}

# This stack's own share, as the shared environment sees it; the Api and the Worker mount it by this name. The one
# thing this stack adds to the environment, under a name of its own.
resource "azurerm_container_app_environment_storage" "uploads" {
  name                         = "uploads-tf"
  container_app_environment_id = data.azurerm_container_app_environment.shared.id
  account_name                 = azurerm_storage_account.main.name
  share_name                   = azurerm_storage_share.uploads.name
  access_key                   = azurerm_storage_account.main.primary_access_key
  access_mode                  = "ReadWrite"
}

# --- Images -------------------------------------------------------------------------------------------------------

# Terraform does not build images: this runs the shared script once per tag. It waits for both role assignments, so
# the minutes the build takes also give them time to reach the registry and the vault before the first app starts.
resource "terraform_data" "images" {
  triggers_replace = [var.image_tag, azurerm_container_registry.main.id]

  provisioner "local-exec" {
    interpreter = ["powershell", "-NoProfile", "-ExecutionPolicy", "Bypass", "-Command"]
    command     = "& '${path.module}/../scripts/push-images.ps1' -Registry ${azurerm_container_registry.main.name} -Tag ${var.image_tag}"
  }

  depends_on = [azurerm_role_assignment.acr_pull, azurerm_role_assignment.secrets_user]
}
