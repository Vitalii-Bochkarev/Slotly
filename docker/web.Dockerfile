FROM node:24-alpine AS build
WORKDIR /src
COPY Slotly.Web/package.json Slotly.Web/package-lock.json ./
RUN npm ci
COPY Slotly.Web/ ./
RUN npm run build

FROM nginx:stable-alpine
COPY docker/nginx.conf /etc/nginx/conf.d/default.conf
COPY --from=build /src/dist/ /usr/share/nginx/html/
EXPOSE 8080
