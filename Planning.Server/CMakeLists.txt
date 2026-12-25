cmake_minimum_required(VERSION 3.24)
project(planning_cpp_server LANGUAGES CXX)

enable_testing()

find_package(Protobuf CONFIG REQUIRED)
find_package(gRPC CONFIG REQUIRED)

set(PROTO_DIR "${CMAKE_CURRENT_SOURCE_DIR}/../proto")
set(PROTO_FILE "${PROTO_DIR}/planning.proto")
set(GENERATED_DIR "${CMAKE_CURRENT_BINARY_DIR}/generated")
set(PROTO_SOURCES
    "${GENERATED_DIR}/planning.pb.cc"
    "${GENERATED_DIR}/planning.grpc.pb.cc")
set(PROTO_HEADERS
    "${GENERATED_DIR}/planning.pb.h"
    "${GENERATED_DIR}/planning.grpc.pb.h")

add_custom_command(
    OUTPUT ${PROTO_SOURCES} ${PROTO_HEADERS}
    COMMAND ${CMAKE_COMMAND} -E make_directory "${GENERATED_DIR}"
    COMMAND protobuf::protoc
        --proto_path=${PROTO_DIR}
        --cpp_out=${GENERATED_DIR}
        --grpc_out=${GENERATED_DIR}
        --plugin=protoc-gen-grpc=$<TARGET_FILE:gRPC::grpc_cpp_plugin>
        "${PROTO_FILE}"
    DEPENDS "${PROTO_FILE}" protobuf::protoc gRPC::grpc_cpp_plugin
    VERBATIM)

add_executable(planning_cpp_server
    main.cpp
    ${PROTO_SOURCES}
    ${PROTO_HEADERS})
target_compile_features(planning_cpp_server PRIVATE cxx_std_20)
target_include_directories(planning_cpp_server PRIVATE "${GENERATED_DIR}")
target_link_libraries(planning_cpp_server PRIVATE gRPC::grpc++ protobuf::libprotobuf)

add_executable(schedule_validation_test schedule_validation_test.cpp)
target_compile_features(schedule_validation_test PRIVATE cxx_std_20)
target_include_directories(schedule_validation_test PRIVATE "${CMAKE_CURRENT_SOURCE_DIR}")
add_test(NAME schedule_validation COMMAND schedule_validation_test)
