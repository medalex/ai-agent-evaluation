# Build context: the mocks folder (the project references Mock.Common).
FROM --platform=$BUILDPLATFORM mcr.microsoft.com/dotnet/sdk:10.0 AS build
ARG TARGETARCH
WORKDIR /src

COPY Mock.Common/Mock.Common.csproj Mock.Common/
COPY Mock.Hospital.Api/Mock.Hospital.Api.csproj Mock.Hospital.Api/
RUN dotnet restore Mock.Hospital.Api/Mock.Hospital.Api.csproj -a $TARGETARCH

COPY Mock.Common/ Mock.Common/
COPY Mock.Hospital.Api/ Mock.Hospital.Api/
RUN dotnet publish Mock.Hospital.Api/Mock.Hospital.Api.csproj -c Release -o /out --no-restore -a $TARGETARCH

FROM mcr.microsoft.com/dotnet/aspnet:10.0
WORKDIR /app
COPY --from=build /out ./
EXPOSE 8080
ENV ASPNETCORE_URLS=http://+:8080
ENTRYPOINT ["dotnet", "Mock.Hospital.Api.dll"]
