variable "project" {
  description = "Name prefix for created resources"
  type        = string
  default     = "gravir-glyph"
}

# Check current types in the Hetzner console before changing this.
# cx23 (2 vCPU, 4 GB RAM, x86) in EU is $6.49/mo — cheapest tier that cleanly
# runs on-box .NET + Vite Docker builds without OOMing.
variable "server_type" {
  type    = string
  default = "cx23"
}

variable "location" {
  description = "fsn1 / nbg1 / hel1 (EU, cheapest) or ash / hil (US)."
  type        = string
  default     = "fsn1"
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
