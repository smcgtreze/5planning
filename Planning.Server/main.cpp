#include <iostream>
#include <string>

#include <grpcpp/grpcpp.h>

#include "planning.grpc.pb.h"

namespace {

class PlanningService final : public planning::v1::PlanningService::Service
{
public:
    grpc::Status GetServerInfo(
        grpc::ServerContext*,
        const google::protobuf::Empty*,
        planning::v1::ServerInfo* response) override
    {
        response->set_name("Planning C++ gRPC Server");
        response->set_version("0.1.0");
        return grpc::Status::OK;
    }
};

} // namespace

int main(int argc, char** argv)
{
    const std::string port = argc > 1 ? argv[1] : "50052";
    const std::string address = "127.0.0.1:" + port;
    PlanningService service;
    grpc::ServerBuilder builder;
    builder.AddListeningPort(address, grpc::InsecureServerCredentials());
    builder.RegisterService(&service);
    auto server = builder.BuildAndStart();
    if (!server)
    {
        std::cerr << "Failed to start gRPC server at " << address << '\n';
        return 1;
    }

    std::cout << "C++ gRPC server listening on " << address << std::endl;
    server->Wait();
    return 0;
}
