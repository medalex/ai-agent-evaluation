# Build context: the mocks folder (the project references Mock.Common).
FROM --platform=$BUILDPLATFORM mcr.microsoft.com/dotnet/sdk:10.0 AS build
ARG TARGETARCH
WORKDIR /src

COPY Mock.Common/Mock.Common.csproj Mock.Common/
COPY Mock.LabA.Api/Mock.LabA.Api.csproj Mock.LabA.Api/
RUN dotnet restore Mock.LabA.Api/Mock.LabA.Api.csproj -a $TARGETARCH

COPY Mock.Common/ Mock.Common/
COPY Mock.LabA.Api/ Mock.LabA.Api/
RUN dotnet publish Mock.LabA.Api/Mock.LabA.Api.csproj -c Release -o /out --no-restore -a $TARGETARCH

FROM mcr.microsoft.com/dotnet/aspnet:10.0
WORKDIR /app
COPY --from=build /out ./
EXPOSE 8080
ENV ASPNETCORE_URLS=http://+:8080
ENTRYPOINT ["dotnet", "Mock.LabA.Api.dll"]
