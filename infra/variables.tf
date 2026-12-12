variable "project" {
  description = "Name prefix for created resources"
  type        = string
  default     = "gravir-glyph"
}

# Check current types in the Hetzner console before changing this.
# cx22 is x86. cax11 is ARM and cheaper, but then your .NET image
# must be built for linux/arm64.
variable "server_type" {
  type    = string
  default = "cx22"
}

variable "location" {
  description = "nbg1 / fsn1 / hel1 (EU) or ash / hil (US). Pick the one near your players."
  type        = string
  default     = "ash"
}

variable "domain" {
  description = "Hostname for the app, e.g. gravir-glyph.audiet.dev. Caddy gets a TLS cert for this."
  type        = string
}

variable "repo_url" {
  description = "Public git repo containing docker-compose.yml, caddyfile, api/ and web/"
  type        = string
}

variable "ssh_public_key_path" {
  type    = string
  default = "~/.ssh/id_ed25519.pub"
}

variable "ssh_allowed_ips" {
  description = "Lock SSH to your own IP, e.g. [\"203.0.113.7/32\"]. Required so SSH is never silently open to the world."
  type        = list(string)
}
