variable "location" {
  description = "Azure region. Must be the region of the shared Container Apps environment."
  type        = string
  default     = "northeurope"
}

variable "resource_group_name" {
  type    = string
  default = "rg-custimp-terraform"
}

# A trial subscription may hold one Container Apps environment in total, and the az CLI stack has it. This stack
# runs its apps in that environment and only adds its own file-share entry to it.
variable "environment_name" {
  type    = string
  default = "cae-custimp"
}

variable "environment_resource_group" {
  type    = string
  default = "rg-customerimport-demo"
}

variable "image_tag" {
  description = "Tag of the four images; the deployment builds and pushes them under this tag. Use the short commit id."
  type        = string
}
