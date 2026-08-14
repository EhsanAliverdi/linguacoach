FROM node:22-alpine AS build
WORKDIR /app
COPY package*.json ./
# 2026-08-13 — --legacy-peer-deps: @angular/animations@19.2.25's peer range on @angular/common is
# an exact "19.2.25", but @angular/common's own declared range ("^19.2.0") lets npm's strict
# resolver land on 19.2.24 instead — a real but harmless version-drift artifact (confirmed: the
# working local dev node_modules already has this exact combination). Plain `npm ci` refuses to
# proceed over it; this workaround was never reached before because every prior `docker compose
# build web` died on the multi-hour build-context transfer first (see the new
# src/LinguaCoach.Web/.dockerignore's own comment) — this is the first time `npm ci` itself ever
# actually ran in this container.
RUN npm ci --legacy-peer-deps
COPY . .
RUN npm run build -- --configuration production

FROM nginx:alpine AS runtime
COPY --from=build /app/dist/lingua-coach.web/browser /usr/share/nginx/html
COPY nginx.conf /etc/nginx/conf.d/default.conf
EXPOSE 80
