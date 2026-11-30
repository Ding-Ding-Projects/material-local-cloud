"""Python entry point for the local Lambda service.

It speaks the Lambda Runtime API on the loopback address passed in AWS_LAMBDA_RUNTIME_API
(host:port/token) and opens no other connection.
"""
import http.client
import importlib
import json
import os
import sys
import time
import traceback

api = os.environ.get("AWS_LAMBDA_RUNTIME_API", "")
host_port, _, tail = api.partition("/")
base_path = "/" + tail if tail else ""
host_name, _, port_text = host_port.partition(":")

root = os.environ.get("LAMBDA_TASK_ROOT", ".")
opt = os.environ.get("AWS_LAMBDA_OPT_DIR", "")
version_tag = "python%d.%d" % sys.version_info[:2]
for candidate in (
    os.path.join(opt, "python", "lib", version_tag, "site-packages") if opt else "",
    os.path.join(opt, "python") if opt else "",
    root,
):
    if candidate and candidate not in sys.path:
        sys.path.insert(0, candidate)

try:
    sys.stdout.reconfigure(line_buffering=True, encoding="utf-8")
    sys.stderr.reconfigure(line_buffering=True, encoding="utf-8")
except Exception:
    pass

deadline_ms = 0


def call(method, route, body=None, headers=None):
    connection = http.client.HTTPConnection(host_name, int(port_text), timeout=None)
    try:
        connection.request(method, base_path + route, body=body, headers=headers or {})
        response = connection.getresponse()
        data = response.read()
        return response.status, {k.lower(): v for k, v in response.getheaders()}, data
    finally:
        connection.close()


class Context:
    def __init__(self, headers):
        self.function_name = os.environ.get("AWS_LAMBDA_FUNCTION_NAME")
        self.function_version = os.environ.get("AWS_LAMBDA_FUNCTION_VERSION")
        self.invoked_function_arn = headers.get("lambda-runtime-invoked-function-arn")
        self.memory_limit_in_mb = os.environ.get("AWS_LAMBDA_FUNCTION_MEMORY_SIZE")
        self.aws_request_id = headers.get("lambda-runtime-aws-request-id")
        self.log_group_name = os.environ.get("AWS_LAMBDA_LOG_GROUP_NAME")
        self.log_stream_name = os.environ.get("AWS_LAMBDA_LOG_STREAM_NAME")
        self.identity = _json(headers.get("lambda-runtime-cognito-identity"))
        self.client_context = _json(headers.get("lambda-runtime-client-context"))

    def get_remaining_time_in_millis(self):
        return max(0, int(deadline_ms - time.time() * 1000))


def _json(text):
    try:
        return json.loads(text) if text else None
    except ValueError:
        return None


def error_body(error, request_id=""):
    return {
        "errorMessage": str(error),
        "errorType": getattr(error, "mlc_type", type(error).__name__),
        "requestId": request_id,
        "stackTrace": [line.rstrip("\n") for line in traceback.format_tb(error.__traceback__)],
    }


class Tagged(Exception):
    def __init__(self, message, kind):
        super().__init__(message)
        self.mlc_type = kind


def load_handler():
    spec = os.environ.get("_HANDLER", "")
    module_name, _, function_name = spec.rpartition(".")
    if not module_name or not function_name:
        raise Tagged("Bad handler '%s'" % spec, "Runtime.MalformedHandlerName")
    try:
        module = importlib.import_module(module_name)
    except ImportError as error:
        raise Tagged("Unable to import module '%s': %s" % (module_name, error), "Runtime.ImportModuleError")
    except SyntaxError as error:
        raise Tagged("Syntax error in module '%s': %s" % (module_name, error), "Runtime.UserCodeSyntaxError")
    handler = getattr(module, function_name, None)
    if not callable(handler):
        raise Tagged("Handler '%s' missing on module '%s'" % (function_name, module_name), "Runtime.HandlerNotFound")
    return handler


def main():
    global deadline_ms
    try:
        handler = load_handler()
    except Exception as error:
        call("POST", "/2018-06-01/runtime/init/error", json.dumps(error_body(error)).encode(),
             {"Content-Type": "application/json", "Lambda-Runtime-Function-Error-Type": getattr(error, "mlc_type", type(error).__name__)})
        sys.exit(1)
    while True:
        _, headers, body = call("GET", "/2018-06-01/runtime/invocation/next")
        request_id = headers["lambda-runtime-aws-request-id"]
        deadline_ms = int(headers["lambda-runtime-deadline-ms"])
        if headers.get("lambda-runtime-trace-id"):
            os.environ["_X_AMZN_TRACE_ID"] = headers["lambda-runtime-trace-id"]
        failure = None
        payload = b"null"
        try:
            event = json.loads(body.decode("utf-8")) if body else None
            result = handler(event, Context(headers))
            try:
                payload = json.dumps(result).encode("utf-8")
            except (TypeError, ValueError) as error:
                raise Tagged("Unable to marshal response: %s" % error, "Runtime.MarshalError")
        except BaseException as error:
            if isinstance(error, SystemExit):
                raise
            failure = error
        sys.stdout.write("\x01MLC-END %s\n" % request_id)
        sys.stdout.flush()
        if failure is None:
            call("POST", "/2018-06-01/runtime/invocation/%s/response" % request_id, payload, {"Content-Type": "application/json"})
        else:
            call("POST", "/2018-06-01/runtime/invocation/%s/error" % request_id, json.dumps(error_body(failure, request_id)).encode(),
                 {"Content-Type": "application/json", "Lambda-Runtime-Function-Error-Type": getattr(failure, "mlc_type", type(failure).__name__)})


main()
