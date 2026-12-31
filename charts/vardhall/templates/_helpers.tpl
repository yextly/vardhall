{{/* The names of Services follow from it, the longest one with "-dependency-track-plugin". Shortening could give two releases the same names */}}
{{- define "vardhall.fullname" -}}
{{- $name := ternary .Release.Name (printf "%s-%s" .Release.Name .Chart.Name) (contains .Chart.Name .Release.Name) -}}
{{- if or (gt (len $name) 38) (not (regexMatch "^[a-z]([a-z0-9-]*[a-z0-9])?$" $name)) -}}
{{- fail (printf "The name %q cannot be used. It is made of the release name and the chart name, and Services are named after it. It has to start with a small letter, and have only small letters, digits and hyphens, 38 characters at most. Choose another release name. In Argo CD, that is helm.releaseName." $name) -}}
{{- end -}}
{{- $name -}}
{{- end }}

{{/* Of one part. Takes a list with the context and the name of the part */}}
{{- define "vardhall.selector" -}}
{{- $context := index . 0 -}}
app.kubernetes.io/name: {{ $context.Chart.Name }}
app.kubernetes.io/instance: {{ $context.Release.Name | quote }}
app.kubernetes.io/component: {{ index . 1 }}
{{- end }}

{{- define "vardhall.labels" -}}
{{- $context := index . 0 -}}
{{ include "vardhall.selector" . }}
app.kubernetes.io/version: {{ $context.Chart.AppVersion | replace "+" "_" | quote }}
app.kubernetes.io/managed-by: {{ $context.Release.Service }}
helm.sh/chart: {{ printf "%s-%s" $context.Chart.Name $context.Chart.Version | replace "+" "_" | trunc 63 | trimSuffix "-" }}
{{- end }}

{{- define "vardhall.image" -}}
{{- $context := index . 0 -}}
{{- printf "%s/vardhall-%s:%s" $context.Values.image.registry (index . 1) ($context.Values.image.tag | default $context.Chart.AppVersion) | quote -}}
{{- end }}

{{/* What every pod has */}}
{{- define "vardhall.pod" -}}
automountServiceAccountToken: false
# Otherwise each Service of the namespace becomes a variable, and the programs read their settings from variables
enableServiceLinks: false
securityContext:
  runAsNonRoot: true
  seccompProfile: { type: RuntimeDefault }
{{- with .Values.image.pullSecrets }}
imagePullSecrets:
  {{- range . }}
  - name: {{ . | quote }}
  {{- end }}
{{- end }}
{{- with .Values.nodeSelector }}
nodeSelector:
  {{- toYaml . | nindent 2 }}
{{- end }}
{{- end }}

{{- define "vardhall.securityContext" -}}
allowPrivilegeEscalation: false
readOnlyRootFilesystem: true
capabilities: { drop: [ALL] }
{{- end }}

{{- define "vardhall.pluginKey" -}}
- name: VARDHALL_PLUGIN_KEY
  valueFrom: { secretKeyRef: { name: {{ .Values.pluginKey.existingSecret | quote }}, key: plugin-key } }
{{- end }}

{{/* .NET reads all of these directories. The first one is in the images */}}
{{- define "vardhall.certificateVariable" -}}
{{- if .Values.certificates.configMap }}
- name: SSL_CERT_DIR
  value: /etc/ssl/certs:/certificates
{{- end }}
{{- end }}

{{- define "vardhall.mounts" -}}
- { name: tmp, mountPath: /tmp }
{{- if .Values.certificates.configMap }}
- { name: certificates, mountPath: /certificates, readOnly: true }
{{- end }}
{{- end }}

{{- define "vardhall.volumes" -}}
- name: tmp
  emptyDir: {}
{{- with .Values.certificates.configMap }}
- name: certificates
  configMap: { name: {{ . | quote }} }
{{- end }}
{{- end }}

{{/* The plugins that are on. The one for Dependency-Track is first, because the hub takes the builds from the first plugin that has them */}}
{{- define "vardhall.plugins" -}}
{{- $plugins := .Values.plugins -}}
- name: dependency-track-plugin
  options:
    dependency-track: {{ .Values.dependencyTrack.address | quote }}
  resources: {{ toJson $plugins.dependencyTrack.resources }}
{{- with $plugins.endOfLife }}
{{- if .enabled }}
- name: end-of-life-plugin
  options:
    endoflife-date: {{ .source | quote }}
  resources: {{ toJson .resources }}
{{- end }}
{{- end }}
{{- with $plugins.fixedVersions }}
{{- if .enabled }}
- name: fixed-versions-plugin
  options:
    ubuntu-releases: {{ join "," .ubuntuReleases | quote }}
    dotnet-releases: {{ join "," .dotnetReleases | quote }}
    ubuntu-security: {{ .ubuntuSource | quote }}
    dotnet-metadata: {{ .dotnetSource | quote }}
  resources: {{ toJson .resources }}
{{- end }}
{{- end }}
{{- with $plugins.kubernetes }}
{{- if .enabled }}
- name: kubernetes-plugin
  options:
    list: {{ .source | quote }}
  resources: {{ toJson .resources }}
{{- end }}
{{- end }}
{{- end }}

{{- define "vardhall.hubVariables" -}}
- name: VARDHALL_DATABASE
  valueFrom: { secretKeyRef: { name: {{ .Values.postgresql.existingSecret | quote }}, key: connection } }
{{- include "vardhall.certificateVariable" . }}
{{- end }}

{{/* Values in which somebody could type a password. The schema cannot check them, because Helm prints what a schema refuses */}}
{{- define "vardhall.checkValues" -}}
{{- $port := ":(6553[0-5]|655[0-2][0-9]|65[0-4][0-9]{2}|6[0-4][0-9]{3}|[1-5][0-9]{4}|[1-9][0-9]{0,3})" -}}
{{- $address := printf "^https?://([^\\s/?#@:]+|\\[[0-9a-fA-F:.]+\\])(%s)?(/[^\\s?#@]*)?$" $port -}}
{{- $isAddress := "has to be an address such as http://dependency-track.example.com:8080, without a user name, a password and a query" -}}
{{- $name := "^[a-z0-9]([a-z0-9.-]*[a-z0-9])?$" -}}
{{- $isName := "has to be the name of a Secret, and not what is in it" -}}
{{- $registry := printf "^[a-z0-9]([a-z0-9.-]*[a-z0-9])?(%s)?(/[a-z0-9]([a-z0-9._-]*[a-z0-9])?)*$" $port -}}
{{- $checks := list
  (list "dependencyTrack.address" .Values.dependencyTrack.address $address $isAddress)
  (list "plugins.endOfLife.source" .Values.plugins.endOfLife.source $address $isAddress)
  (list "plugins.fixedVersions.ubuntuSource" .Values.plugins.fixedVersions.ubuntuSource $address $isAddress)
  (list "plugins.fixedVersions.dotnetSource" .Values.plugins.fixedVersions.dotnetSource $address $isAddress)
  (list "plugins.kubernetes.source" .Values.plugins.kubernetes.source $address $isAddress)
  (list "postgresql.existingSecret" .Values.postgresql.existingSecret $name $isName)
  (list "dependencyTrack.existingSecret" .Values.dependencyTrack.existingSecret $name $isName)
  (list "pluginKey.existingSecret" .Values.pluginKey.existingSecret $name $isName)
  (list "ingress.tlsSecret" .Values.ingress.tlsSecret $name $isName)
  (list "image.registry" .Values.image.registry $registry "has to be a registry such as registry.example.com/mirror, without https://, a user name and a password")
-}}
{{- range $checks -}}
{{- $value := index . 1 -}}
{{- if and $value (not (regexMatch (index . 2) $value)) -}}
{{- fail (printf "%s %s. The value is not shown here, because it could have a password." (index . 0) (index . 3)) -}}
{{- end -}}
{{- end -}}
{{- range .Values.image.pullSecrets -}}
{{- if not (regexMatch $name .) -}}
{{- fail (printf "image.pullSecrets %s. The value is not shown here, because it could have a password." $isName) -}}
{{- end -}}
{{- end -}}
{{- end }}
