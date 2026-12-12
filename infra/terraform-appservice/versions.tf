terraform {
  required_version = ">= 1.9"

  required_providers {
    azurerm = {
      source  = "hashicorp/azurerm"
      version = "~> 4.0"
    }
    # Key Vault secrets are written through the Azure Resource Manager API (like a Bicep file does), so the person
    # running Terraform needs no data-plane role on the vault.
    azapi = {
      source  = "Azure/azapi"
      version = "~> 2.0"
    }
    random = {
      source  = "hashicorp/random"
      version = "~> 3.6"
    }
  }
}

# The subscription comes from ARM_SUBSCRIPTION_ID (see README.md); the sign-in from `az login`.
provider "azurerm" {
  features {
    key_vault {
      # A destroyed demo vault is purged, so its name is free again at once.
      purge_soft_delete_on_destroy = true
    }
    resource_group {
      prevent_deletion_if_contains_resources = false
    }
  }
}

provider "azapi" {}
