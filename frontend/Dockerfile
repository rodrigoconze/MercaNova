# syntax=docker/dockerfile:1
# SPA Angular servida por nginx, que además hace proxy de /api a la API. Contexto: frontend/
FROM node:24-alpine AS build
WORKDIR /src
COPY package.json package-lock.json ./
RUN npm ci --no-audit --no-fund
COPY . .
RUN npx ng build --configuration production

FROM nginx:1.30-alpine AS runtime
COPY nginx.conf /etc/nginx/conf.d/default.conf
COPY --from=build /src/dist/mercanova-web/browser /usr/share/nginx/html
EXPOSE 80
