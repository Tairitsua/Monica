{{/* Resolve the repository and immutable digest selected by the publisher. */}}
{{- define "monica.image" -}}
{{- $file := required "Package release-images.json beside Chart.yaml before rendering" (.root.Files.Get "release-images.json") -}}
{{- $images := mustFromJson $file -}}
{{- $image := required (printf "Missing release image %s" .family) (get $images .family) -}}
{{- $registry := required "Image registry is required" (default $image.registry .root.Values.global.imageRegistry) -}}
{{- if not (regexMatch "^[a-zA-Z0-9.-]+(:[0-9]+)?$" $registry) -}}{{ fail "Use an image registry host with an optional port" }}{{- end -}}
{{- if not (regexMatch "^sha256:[a-f0-9]{64}$" (default "" $image.digest)) -}}{{ fail (printf "Invalid %s image digest" .family) }}{{- end -}}
{{- printf "%s/%s:%s@%s" $registry (required "Image repository is required" $image.repository) (required "Image tag is required" $image.tag) $image.digest -}}
{{- end -}}

{{- define "monica.workloadName" -}}
{{- $name := printf "%s-%s" .release (default .appId .workload.name) -}}
{{- if or (gt (len $name) 63) (not (regexMatch "^[a-z]([-a-z0-9]*[a-z0-9])?$" $name)) -}}
{{- fail (printf "Use a short DNS label for the release and workload name for AppId %s" .appId) -}}
{{- end -}}
{{- $name -}}
{{- end -}}

{{/* Produce the complete environment for every host in the release. */}}
{{- define "monica.environment" -}}
{{- if not .Values.workloads -}}{{ fail "Supply the complete workloads map" }}{{- end -}}
{{- $applications := dict -}}
{{- $owners := dict -}}
{{- $names := dict -}}
{{- range $appId, $workload := .Values.workloads -}}
{{- $name := include "monica.workloadName" (dict "release" $.Release.Name "appId" $appId "workload" $workload) -}}
{{- if hasKey $names $name -}}{{ fail (printf "Duplicate workload name %s" $name) }}{{- end -}}
{{- $_ := set $names $name true -}}
{{- if not (kindIs "slice" $workload.roles) -}}{{ fail (printf "%s must declare a roles array" $appId) }}{{- end -}}
{{- range $role := $workload.roles -}}
{{- if hasKey $owners $role -}}{{ fail (printf "Role %s is assigned more than once" $role) }}{{- end -}}
{{- $_ := set $owners $role $appId -}}
{{- end -}}
{{- $_ := set $applications $appId (dict "AppName" (default $appId $workload.appName) "Roles" $workload.roles) -}}
{{- end -}}
{{- $environment := deepCopy .Values.startup -}}
{{- range $section, $value := $environment -}}
{{- if or (contains ":" $section) (eq (lower $section) "deployment") -}}{{ fail (printf "Reserved Startup section %s" $section) }}{{- end -}}
{{- if eq (lower $section) "application" -}}
{{- if not (kindIs "map" $value) -}}{{ fail "Application must be a JSON object" }}{{- end -}}
{{- range $key, $_ := $value -}}
{{- if or (contains ":" $key) (has (lower $key) (list "appid" "appname" "environmentfiles")) -}}{{ fail (printf "Chart owns Application:%s" $key) }}{{- end -}}
{{- end -}}
{{- end -}}
{{- end -}}
{{- $_ := set $environment "Deployment" (dict "Scope" (required "Set deployment.scope" .Values.deployment.scope) "Applications" $applications) -}}
{{- $environment | mustToJson -}}
{{- end -}}
