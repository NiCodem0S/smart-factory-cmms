# Stage 1: Build static React + TypeScript bundle with Vite
FROM node:22-alpine AS build
WORKDIR /src

COPY ui/package.json ui/package-lock.json ./
RUN npm ci

COPY ui/ ./

# Same-origin /api path works cleanly behind Caddy/Nginx with HttpOnly refresh cookies & SignalR
ARG VITE_API_BASE_URL=/api
ENV VITE_API_BASE_URL=${VITE_API_BASE_URL}

RUN npm run build

# Stage 2: Lightweight Caddy server serving static SPA + reverse-proxying API & SignalR
FROM caddy:2.8-alpine AS runtime

COPY --from=build /src/dist /srv
COPY deploy/Caddyfile.https /etc/caddy/Caddyfile

EXPOSE 80 443
