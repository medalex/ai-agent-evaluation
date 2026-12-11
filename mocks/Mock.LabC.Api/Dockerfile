FROM --platform=$BUILDPLATFORM mcr.microsoft.com/dotnet/sdk:10.0 AS build
ARG TARGETARCH
WORKDIR /src

COPY Mock.LabC.Api.csproj ./
RUN dotnet restore Mock.LabC.Api.csproj -a $TARGETARCH

COPY . ./
RUN dotnet publish Mock.LabC.Api.csproj -c Release -o /out --no-restore -a $TARGETARCH

FROM mcr.microsoft.com/dotnet/aspnet:10.0
WORKDIR /app
COPY --from=build /out ./
EXPOSE 8080
ENV ASPNETCORE_URLS=http://+:8080
ENTRYPOINT ["dotnet", "Mock.LabC.Api.dll"]
