FROM --platform=$BUILDPLATFORM mcr.microsoft.com/dotnet/sdk:10.0 AS build
ARG TARGETARCH
WORKDIR /src

COPY Mock.Hospital.Api.csproj ./
RUN dotnet restore Mock.Hospital.Api.csproj -a $TARGETARCH

COPY . ./
RUN dotnet publish Mock.Hospital.Api.csproj -c Release -o /out --no-restore -a $TARGETARCH

FROM mcr.microsoft.com/dotnet/aspnet:10.0
WORKDIR /app
COPY --from=build /out ./
EXPOSE 8080
ENV ASPNETCORE_URLS=http://+:8080
ENTRYPOINT ["dotnet", "Mock.Hospital.Api.dll"]
