# 010. Run migrations as a separate job

Status: Accepted

Runtime pods use the same published image as the one-shot migration Job. Only
the Job receives schema-change credentials. Releases use an image digest and
a release-specific Job name supplied by the site overlay. Proxy trust,
certificates, and client-specific callbacks are supplied by the site.
