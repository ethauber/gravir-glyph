output "server_ipv4" {
  value       = hcloud_server.app.ipv4_address
  description = "Point an A record for your domain at this address."
}

output "next_step" {
  value = "Create an A record: ${var.domain} -> ${hcloud_server.app.ipv4_address}, then wait a minute for Caddy to issue the cert."
}

# No password output. Secrets are generated on the box and stay there.
# If you ever need the DB password: ssh in and read /opt/app/.env
